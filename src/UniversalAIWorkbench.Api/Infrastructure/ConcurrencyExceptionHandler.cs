using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Turns a lost optimistic-concurrency race into 409 rather than 500.
///
/// Rows carry PostgreSQL's <c>xmin</c> as a concurrency token, so two writers editing the same row
/// means the second one's update matches no rows and EF throws. That had been mapped nowhere: the
/// caller was told the server had failed, which is both wrong and unactionable. Nothing broke, and
/// nothing was lost - somebody else simply got there first.
///
/// 409 is the difference between "try again and it might work" and "your copy is stale; re-read and
/// decide". Only the second is true here, and only the second stops a client from retrying a write
/// that would overwrite a change it has never seen.
///
/// The detail is deliberately generic. Which row lost, and to whom, is a fact about other tenants'
/// or other users' activity, and the caller's own next step is the same either way: re-read.
/// </summary>
public sealed class ConcurrencyExceptionHandler : IExceptionHandler
{
    private readonly ILogger<ConcurrencyExceptionHandler> _logger;

    public ConcurrencyExceptionHandler(ILogger<ConcurrencyExceptionHandler> logger) =>
        _logger = logger;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        // Unwrapped for the same reason the quota handler unwraps: a concurrency failure raised
        // inside a parallel step or a repository wrapper arrives wrapped, and it is still a
        // concurrency failure.
        if (Unwrap(exception) is not { } concurrency)
        {
            return false;
        }

        // Information, not error. Losing a race is an expected outcome of allowing concurrent
        // edits, and logging it at error level would make a working system look broken.
        _logger.LogInformation(
            "A concurrent update was rejected on {Path}: {Message}",
            context.Request.Path, concurrency.Message);

        context.Response.StatusCode = StatusCodes.Status409Conflict;

        await context.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "The record changed while you were editing it",
                Detail =
                    "Someone else updated this record first. Nothing was changed by your request. "
                    + "Re-read the record and apply your change again.",
                Extensions =
                {
                    ["code"] = "concurrency.conflict",
                    ["correlationId"] = context.Items[CorrelationIdMiddleware.HeaderName] as string
                }
            },
            cancellationToken);

        return true;
    }

    private static DbUpdateConcurrencyException? Unwrap(Exception exception)
    {
        for (var depth = 0; depth < 10; depth++)
        {
            switch (exception)
            {
                case DbUpdateConcurrencyException concurrency:
                    return concurrency;

                case AggregateException aggregate when aggregate.InnerExceptions.Count > 0:
                    return aggregate.InnerExceptions
                        .Select(Unwrap)
                        .FirstOrDefault(inner => inner is not null);

                default:
                    if (exception.InnerException is null)
                    {
                        return null;
                    }

                    exception = exception.InnerException;
                    break;
            }
        }

        return null;
    }
}
