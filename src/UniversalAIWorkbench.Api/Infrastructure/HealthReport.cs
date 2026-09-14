using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Writes a readiness report that names each dependency instead of only the aggregate.
/// </summary>
/// <remarks>
/// The default writer returns the single word "Healthy" or "Unhealthy". That is enough for a load
/// balancer, which only reads the status code, but it is not enough for a person: when readiness
/// fails, the next question is always <em>which</em> dependency, and the plain-text body cannot
/// answer it.
///
/// The status code is unchanged, so every existing consumer - the container healthcheck, CI, and
/// the start script - behaves exactly as before. Only the body gains detail.
///
/// The description of a failing check is included because it is written by our own health checks.
/// The exception is deliberately not: it can carry a connection string, and a readiness endpoint
/// is anonymous.
/// </remarks>
internal static class HealthReportWriter
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";

        var payload = new
        {
            status = report.Status.ToString(),
            totalDurationMs = (int)report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString(),
                durationMs = (int)entry.Value.Duration.TotalMilliseconds,
                tags = entry.Value.Tags,
                description = entry.Value.Status == HealthStatus.Healthy ? null : entry.Value.Description,
            }),
        };

        return context.Response.WriteAsync(JsonSerializer.Serialize(payload, Options));
    }
}
