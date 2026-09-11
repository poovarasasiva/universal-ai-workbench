namespace UniversalAIWorkbench.Domain.Common;

/// <summary>
/// Classification of an expected failure. Maps 1:1 onto a ProblemDetails status at the API edge,
/// so the transport layer never has to guess from exception types.
/// </summary>
public enum ErrorKind
{
    Validation,
    Unauthorized,
    Forbidden,
    NotFound,
    Conflict,
    Timeout,
    RateLimited,
    DependencyUnavailable,
    PolicyViolation,
    WorkflowFailure,
    Unexpected
}

/// <param name="Code">Stable machine-readable code, e.g. "capability.not_authorized".</param>
/// <param name="Message">Safe, user-facing message. Never contains secrets or infrastructure detail.</param>
public sealed record Error(ErrorKind Kind, string Code, string Message)
{
    public static Error Validation(string code, string message) => new(ErrorKind.Validation, code, message);
    public static Error Unauthorized(string code, string message) => new(ErrorKind.Unauthorized, code, message);
    public static Error Forbidden(string code, string message) => new(ErrorKind.Forbidden, code, message);
    public static Error NotFound(string code, string message) => new(ErrorKind.NotFound, code, message);
    public static Error Conflict(string code, string message) => new(ErrorKind.Conflict, code, message);
    public static Error Timeout(string code, string message) => new(ErrorKind.Timeout, code, message);
    public static Error RateLimited(string code, string message) => new(ErrorKind.RateLimited, code, message);
    public static Error Dependency(string code, string message) => new(ErrorKind.DependencyUnavailable, code, message);
    public static Error Policy(string code, string message) => new(ErrorKind.PolicyViolation, code, message);
    public static Error Workflow(string code, string message) => new(ErrorKind.WorkflowFailure, code, message);
}
