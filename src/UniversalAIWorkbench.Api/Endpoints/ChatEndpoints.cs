using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using UniversalAIWorkbench.AI.Chat;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Chat;

namespace UniversalAIWorkbench.Api.Endpoints;

public static class ChatEndpoints
{
    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/chat").WithTags("Chat");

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
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);

        var result = await chatService.CompleteAsync(request, caller, cancellationToken);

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
        IHostEnvironment environment,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger("ChatStream");
        var caller = CallerContextResolver.Resolve(context, environment);

        context.Response.Headers.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        // Disables response buffering in reverse proxies that would otherwise defeat streaming.
        context.Response.Headers["X-Accel-Buffering"] = "no";

        try
        {
            await foreach (var chunk in chatService.StreamAsync(request, caller, cancellationToken))
            {
                if (!chunk.IsSuccess)
                {
                    await WriteEventAsync(context, "error", new
                    {
                        code = chunk.Error!.Code,
                        message = chunk.Error.Message,
                        correlationId = caller.CorrelationId
                    }, cancellationToken);

                    return;
                }

                await WriteEventAsync(context, "token", new { text = chunk.Value }, cancellationToken);
            }

            await WriteEventAsync(context, "done", new { correlationId = caller.CorrelationId }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The client disconnected or cancelled. Downstream work is already cancelled by the
            // shared token; nothing further is owed to a connection that is gone.
            logger.LogInformation("Chat stream cancelled for correlation {CorrelationId}.", caller.CorrelationId);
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
