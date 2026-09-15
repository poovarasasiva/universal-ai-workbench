using System.Text.Json;
using System.Threading.Channels;
using UniversalAIWorkbench.Application.Memory;
using UniversalAIWorkbench.Application.Activity;
using Microsoft.AspNetCore.Mvc;
using UniversalAIWorkbench.AI.Chat;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.AI.Tools;
using UniversalAIWorkbench.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace UniversalAIWorkbench.Api.Endpoints;

public static class ChatEndpoints
{
    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/chat")
            .WithTags("Chat")
            // Concurrency-limited: these calls occupy the model runtime for the whole request.
            .RequireRateLimiting(RateLimiting.Ai);

        group.MapPost("/", CompleteAsync)
            .WithName("Chat")
            .WithSummary("Single-turn assistant response.");

        group.MapPost("/stream", StreamAsync)
            .WithName("ChatStream")
            .WithSummary("Streams the assistant response as server-sent events.");

        return routes;
    }

    /// <summary>
    /// What the platform remembers about this caller, for this turn.
    ///
    /// Returns nothing when memory is off or the caller cannot use it, so the ordinary path costs a
    /// disabled check rather than a query. Failures are swallowed: a chat turn must not fail
    /// because recall did, and the worst case is an answer that does not remember something.
    /// </summary>
    private static async Task<IReadOnlyList<string>?> RecallAsync(
        IMemoryStore memories,
        IOptionsMonitor<MemoryOptions> options,
        CallerContext caller,
        ChatRequest request,
        CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;

        if (!settings.Enabled || !caller.Has(Permissions.MemoryWrite))
        {
            return null;
        }

        try
        {
            var recalled = await memories.RecallAsync(
                caller,
                request.Message,
                request.ConversationId,
                settings.RecallLimit,
                cancellationToken);

            return recalled.Count == 0 ? null : recalled.Select(item => item.Content).ToList();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<IResult> CompleteAsync(
        [FromBody] ChatRequest request,
        HttpContext context,
        ChatService chatService,
        CapabilityToolFactory toolFactory,
        TenantProvider tenantProvider,
        ActivityRecorder activity,
        ConversationService conversations,
        IMemoryStore memoryStore,
        IOptionsMonitor<MemoryOptions> memoryOptions,
        IOptionsMonitor<WorkflowOptions> limits,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);

        // Binds the tenant for this scope before any data access, so every query underneath is
        // filtered to the authenticated tenant whether or not a call site remembers to filter.
        tenantProvider.Assign(caller.TenantId);

        var thread = await ResolveThreadAsync(request, caller, conversations, cancellationToken);
        if (!thread.IsSuccess)
        {
            return thread.Error!.ToProblem(context);
        }

        request = WithServerHistory(request, thread.Value);

        // The assistant surface is not scoped to a workflow, so capabilities are limited by the
        // caller permissions and the deployment allow-list only. The tool-call budget still caps
        // how much work a single request can provoke.
        var budget = new ToolCallBudget(limits.CurrentValue.MaxToolCalls);
        var tools = toolFactory.CreateTools(caller, new CapabilityInvocationContext(), budget);

        var memories = await RecallAsync(memoryStore, memoryOptions, caller, request, cancellationToken);

        var result = await chatService.CompleteAsync(
            request, caller, cancellationToken, tools, activity, memories);

        if (!result.IsSuccess)
        {
            // Nothing is recorded. A thread is a record of what was said, and a question the
            // assistant never answered would be replayed as context next turn as though it had.
            return result.Error!.ToProblem(context);
        }

        if (thread.Value is { } turn)
        {
            await conversations.RecordAsync(
                turn.ConversationId,
                request.Message,
                result.Value.Answer,
                result.Value.ModelId,
                caller,
                cancellationToken);

            return TypedResults.Ok(result.Value with { ConversationId = turn.ConversationId });
        }

        return TypedResults.Ok(result.Value);
    }

    /// <summary>
    /// Resolves the thread for a request, or null when the caller is managing history itself.
    ///
    /// Returning a success containing null rather than throwing keeps the two modes explicit at
    /// every call site: either there is a thread to append to, or there is not.
    /// </summary>
    private static async Task<Result<ConversationTurn?>> ResolveThreadAsync(
        ChatRequest request,
        CallerContext caller,
        ConversationService conversations,
        CancellationToken cancellationToken)
    {
        // A caller that supplies its own history and no conversation id is on the original path,
        // which still works exactly as it did.
        if (!conversations.Enabled || (request.ConversationId is null && request.History.Count > 0))
        {
            return Result<ConversationTurn?>.Success(null);
        }

        var begun = await conversations
            .BeginAsync(request.ConversationId, request.Message, caller, cancellationToken)
            .ConfigureAwait(false);

        return begun.IsSuccess
            ? Result<ConversationTurn?>.Success(begun.Value)
            : Result<ConversationTurn?>.Failure(begun.Error!);
    }

    /// <summary>
    /// Replaces caller-supplied history with the server's compacted record when a thread is in
    /// play. The client cannot rewrite what was already said.
    /// </summary>
    private static ChatRequest WithServerHistory(ChatRequest request, ConversationTurn? thread) =>
        thread is null ? request : request with { History = thread.History };

    /// <summary>
    /// Server-sent events keep the transport trivial: no negotiation, no extra dependency, and it
    /// works through ordinary HTTP infrastructure. Only user-visible text is emitted.
    /// </summary>
    private static async Task StreamAsync(
        [FromBody] ChatRequest request,
        HttpContext context,
        ChatService chatService,
        CapabilityToolFactory toolFactory,
        TenantProvider tenantProvider,
        ActivityRecorder activity,
        ConversationService conversations,
        IMemoryStore memoryStore,
        IOptionsMonitor<MemoryOptions> memoryOptions,
        IOptionsMonitor<WorkflowOptions> limits,
        IHostEnvironment environment,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("ChatStream");
        var caller = CallerContextResolver.Resolve(context, environment);

        tenantProvider.Assign(caller.TenantId);

        var thread = await ResolveThreadAsync(request, caller, conversations, cancellationToken);
        if (!thread.IsSuccess)
        {
            // Before any event is written, so this is still an ordinary problem response rather
            // than an error smuggled into a stream the client has already started reading.
            await thread.Error!.ToProblem(context).ExecuteAsync(context);
            return;
        }

        request = WithServerHistory(request, thread.Value);

        context.Response.Headers.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        // Disables response buffering in reverse proxies that would otherwise defeat streaming.
        context.Response.Headers["X-Accel-Buffering"] = "no";

        // The same tools the non-streaming path builds. Without them a streamed answer would be
        // the model talking to itself while the other endpoint could look things up - the same
        // question answered two different ways depending on which button was pressed.
        var budget = new ToolCallBudget(limits.CurrentValue.MaxToolCalls);
        var tools = toolFactory.CreateTools(caller, new CapabilityInvocationContext(), budget);

        // Tokens and activity arrive from different places and must interleave: a tool call
        // happens in the middle of a generation, and showing it afterwards would defeat the point.
        // Both are funnelled into one channel and written in arrival order.
        var output = Channel.CreateUnbounded<(string Event, object Payload)>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        var pump = Task.Run(async () =>
        {
            try
            {
                await foreach (var item in activity.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    await output.Writer.WriteAsync(("activity", new
                    {
                        id = item.Id,
                        kind = item.Kind.ToString().ToLowerInvariant(),
                        status = item.Status.ToString().ToLowerInvariant(),
                        label = item.Label,
                        detail = item.Detail,
                        durationMs = item.DurationMs,
                        at = item.At
                    }), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // The request ended. Nothing is owed to a stream nobody is reading.
            }
        }, cancellationToken);

        // The streamed answer is reassembled here so it can be recorded in the thread. The client
        // has it token by token; the server needs the whole thing, and asking the client to send
        // it back would make the record of what was said something the client could edit.
        var answer = new System.Text.StringBuilder();
        var faulted = false;

        // Recalled before the stream opens, so a slow query delays the first token rather than
        // arriving after the model has already answered without it.
        var memories = await RecallAsync(memoryStore, memoryOptions, caller, request, cancellationToken);

        var generate = Task.Run(async () =>
        {
            try
            {
                await foreach (var chunk in chatService
                    .StreamAsync(request, caller, cancellationToken, tools, activity, memories)
                    .ConfigureAwait(false))
                {
                    var payload = chunk.IsSuccess
                        ? ("token", (object)new { text = chunk.Value })
                        : ("error", new
                        {
                            code = chunk.Error!.Code,
                            message = chunk.Error.Message,
                            correlationId = caller.CorrelationId
                        });

                    if (chunk.IsSuccess)
                    {
                        answer.Append(chunk.Value);
                    }

                    await output.Writer.WriteAsync(payload, cancellationToken).ConfigureAwait(false);

                    if (!chunk.IsSuccess)
                    {
                        faulted = true;
                        return;
                    }
                }
            }
            finally
            {
                // Completing the recorder ends the activity pump, which ends the merged stream.
                // Done here rather than by a publisher: the request owns the lifetime, and a
                // publisher completing it would silence every later event.
                activity.Complete();
                output.Writer.TryComplete();
            }
        }, cancellationToken);

        try
        {
            await foreach (var (name, payload) in output.Reader
                .ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await WriteEventAsync(context, name, payload, cancellationToken);
            }

            await generate;

            if (thread.Value is { } turn && !faulted && answer.Length > 0)
            {
                // Recorded only on a completed answer. A cancelled turn leaves the thread as it
                // was: the user saw a partial answer, and replaying half an answer as context
                // would make the next turn build on something the assistant never finished saying.
                await conversations.RecordAsync(
                    turn.ConversationId,
                    request.Message,
                    answer.ToString(),
                    modelId: null,
                    caller,
                    CancellationToken.None);
            }

            await WriteEventAsync(
                context,
                "done",
                new { correlationId = caller.CorrelationId, conversationId = thread.Value?.ConversationId },
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The client disconnected or cancelled. Downstream work is already cancelled by the
            // shared token; nothing further is owed to a connection that is gone.
            logger.LogInformation("Chat stream cancelled for correlation {CorrelationId}.", caller.CorrelationId);
        }
        finally
        {
            activity.Complete();
            await Task.WhenAny(pump, Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None));
        }
    }

    private static async Task WriteEventAsync<T>(
        HttpContext context, string eventName, T payload, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, SerializerOptions);

        await context.Response.WriteAsync($"event: {eventName}\n", cancellationToken);
        await context.Response.WriteAsync($"data: {json}\n\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }

    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web);
}
