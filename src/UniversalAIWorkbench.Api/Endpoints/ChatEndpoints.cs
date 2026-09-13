using System.Text.Json;
using System.Threading.Channels;
using UniversalAIWorkbench.Application.Activity;
using Microsoft.AspNetCore.Mvc;
using UniversalAIWorkbench.AI.Chat;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Configuration;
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

    private static async Task<IResult> CompleteAsync(
        [FromBody] ChatRequest request,
        HttpContext context,
        ChatService chatService,
        CapabilityToolFactory toolFactory,
        TenantProvider tenantProvider,
        ActivityRecorder activity,
        IOptionsMonitor<WorkflowOptions> limits,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);

        // Binds the tenant for this scope before any data access, so every query underneath is
        // filtered to the authenticated tenant whether or not a call site remembers to filter.
        tenantProvider.Assign(caller.TenantId);

        // The assistant surface is not scoped to a workflow, so capabilities are limited by the
        // caller permissions and the deployment allow-list only. The tool-call budget still caps
        // how much work a single request can provoke.
        var budget = new ToolCallBudget(limits.CurrentValue.MaxToolCalls);
        var tools = toolFactory.CreateTools(caller, new CapabilityInvocationContext(), budget);

        var result = await chatService.CompleteAsync(request, caller, cancellationToken, tools, activity);

        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : result.Error!.ToProblem(context);
    }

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
        IOptionsMonitor<WorkflowOptions> limits,
        IHostEnvironment environment,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("ChatStream");
        var caller = CallerContextResolver.Resolve(context, environment);

        tenantProvider.Assign(caller.TenantId);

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

        var generate = Task.Run(async () =>
        {
            try
            {
                await foreach (var chunk in chatService
                    .StreamAsync(request, caller, cancellationToken, tools, activity)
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

                    await output.Writer.WriteAsync(payload, cancellationToken).ConfigureAwait(false);

                    if (!chunk.IsSuccess)
                    {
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
            await WriteEventAsync(context, "done", new { correlationId = caller.CorrelationId }, cancellationToken);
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
