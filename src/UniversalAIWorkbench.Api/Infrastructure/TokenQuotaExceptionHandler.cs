using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using UniversalAIWorkbench.Application.Quotas;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Turns an exhausted token budget into 429 rather than 500.
///
/// The refusal is raised deep inside the model pipeline, where <c>IChatClient</c> has no way to
/// return one - so it arrives here as an exception. Without this handler a tenant that had simply
/// used its allowance would be told the server had failed, which is both wrong and unactionable:
/// 500 says "come back and it might work", 429 says "you are out of budget until midnight".
///
/// The message is the guard's, which names the limit and when it resets. That is a deliberate
/// disclosure - it is the caller's own quota, and telling them the number is what makes the
/// response something they can act on.
/// </summary>
public sealed class TokenQuotaExceptionHandler : IExceptionHandler
{
    private readonly ILogger<TokenQuotaExceptionHandler> _logger;

    public TokenQuotaExceptionHandler(ILogger<TokenQuotaExceptionHandler> logger) => _logger = logger;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        // Unwrapped, because the pipeline may surface it through a wrapper - a tool-invocation
        // layer or an aggregate from a parallel step - and a quota refusal that arrives wrapped is
        // still a quota refusal.
        if (Unwrap(exception) is not { } quota)
        {
            // Returning false leaves the exception to the default handler, which is right: this
            // handler knows about one condition and should not be in the business of deciding what
            // every other failure means.
            return false;
        }

        _logger.LogInformation("Refused a request: {Reason}", quota.Message);

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        // No Retry-After in seconds: the budget resets at midnight UTC, and a seconds value
        // computed now would be wrong by the time a client retried on it. The message says when.
        await context.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Token quota exhausted",
                Detail = quota.Message,
                Extensions =
                {
                    ["code"] = "quota.tokens_exhausted",
                    ["correlationId"] = context.Items[CorrelationIdMiddleware.HeaderName] as string
                }
            },
            cancellationToken);

        return true;
    }

    private static TokenQuotaExceededException? Unwrap(Exception exception)
    {
        for (var depth = 0; depth < 10; depth++)
        {
            switch (exception)
            {
                case TokenQuotaExceededException quota:
                    return quota;

                case AggregateException aggregate when aggregate.InnerExceptions.Count > 0:
                    var found = aggregate.InnerExceptions
                        .Select(Unwrap)
                        .FirstOrDefault(inner => inner is not null);

                    return found;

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
