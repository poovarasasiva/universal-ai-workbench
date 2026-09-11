using Microsoft.AspNetCore.Http.HttpResults;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Single mapping from domain failures to RFC 7807 ProblemDetails. Centralising it means every
/// endpoint reports the same shape, and that nothing internal (stack traces, provider messages,
/// connection strings) can reach a client by accident: only the safe Code and Message travel.
/// </summary>
public static class ErrorResults
{
    public static ProblemHttpResult ToProblem(this Error error, HttpContext context)
    {
        var (status, title) = error.Kind switch
        {
            ErrorKind.Validation => (StatusCodes.Status400BadRequest, "Invalid request"),
            ErrorKind.Unauthorized => (StatusCodes.Status401Unauthorized, "Authentication required"),
            ErrorKind.Forbidden => (StatusCodes.Status403Forbidden, "Not permitted"),
            ErrorKind.NotFound => (StatusCodes.Status404NotFound, "Not found"),
            ErrorKind.Conflict => (StatusCodes.Status409Conflict, "Conflict"),
            ErrorKind.Timeout => (StatusCodes.Status504GatewayTimeout, "Timed out"),
            ErrorKind.RateLimited => (StatusCodes.Status429TooManyRequests, "Too many requests"),
            ErrorKind.DependencyUnavailable => (StatusCodes.Status503ServiceUnavailable, "Dependency unavailable"),
            ErrorKind.PolicyViolation => (StatusCodes.Status422UnprocessableEntity, "Blocked by policy"),
            ErrorKind.WorkflowFailure => (StatusCodes.Status500InternalServerError, "Workflow failed"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error")
        };

        return TypedResults.Problem(
            detail: error.Message,
            statusCode: status,
            title: title,
            extensions: new Dictionary<string, object?>
            {
                ["code"] = error.Code,
                ["correlationId"] = context.GetCorrelationId()
            });
    }
}
