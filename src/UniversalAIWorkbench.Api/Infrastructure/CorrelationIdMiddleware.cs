using System.Diagnostics;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Establishes the correlation identity for a request. W3C trace context is the source of truth -
/// the activity's TraceId is reused as the correlation id rather than inventing a parallel scheme,
/// so logs, traces and API responses all agree without a bespoke format.
/// </summary>
public sealed class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";

    private readonly RequestDelegate _next;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var activity = Activity.Current;
        var correlationId = activity?.TraceId.ToString() ?? context.TraceIdentifier;

        context.Items[HeaderName] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;

        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = correlationId,
            ["SpanId"] = activity?.SpanId.ToString() ?? string.Empty
        });

        await _next(context);
    }
}

public static class CorrelationIdExtensions
{
    public static string GetCorrelationId(this HttpContext context) =>
        context.Items.TryGetValue(CorrelationIdMiddleware.HeaderName, out var value) && value is string id
            ? id
            : context.TraceIdentifier;
}
