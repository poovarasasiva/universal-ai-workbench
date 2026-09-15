using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Turns an unreadable request body into 400 rather than 500.
///
/// Minimal APIs raise <see cref="BadHttpRequestException"/> when a body will not bind, and with no
/// handler for it the caller is told the server failed. That is wrong in a way that costs real
/// time: 500 sends somebody to the server logs to look for a fault, when the fix is one character
/// in their JSON. It also hides genuine server errors among client mistakes in every dashboard
/// that counts them.
///
/// Found by sending a policy rule with its effect as a name rather than a number - which is what
/// any client would send, and which now works. The 500 underneath it would have outlived that fix.
///
/// The inner exception's message is included because it names the offending property and position,
/// and it describes the request the caller just sent - not anything about the server's internals or
/// another tenant's data.
/// </summary>
public sealed class MalformedBodyExceptionHandler : IExceptionHandler
{
    private readonly ILogger<MalformedBodyExceptionHandler> _logger;

    public MalformedBodyExceptionHandler(ILogger<MalformedBodyExceptionHandler> logger) =>
        _logger = logger;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not BadHttpRequestException badRequest)
        {
            return false;
        }

        // Information, not error: a client sending bad JSON is an expected event, and logging it
        // at error level would make a working system look broken.
        _logger.LogInformation(
            "A request body could not be read on {Path}: {Message}",
            context.Request.Path, badRequest.InnerException?.Message ?? badRequest.Message);

        context.Response.StatusCode = StatusCodes.Status400BadRequest;

        await context.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "The request body could not be read",
                Detail = badRequest.InnerException?.Message ?? badRequest.Message,
                Extensions =
                {
                    ["code"] = "request.malformed_body",
                    ["correlationId"] = context.Items[CorrelationIdMiddleware.HeaderName] as string
                }
            },
            cancellationToken);

        return true;
    }
}
