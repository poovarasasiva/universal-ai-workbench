using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Tracing;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// Read access to execution traces.
///
/// The audit trail answers "did this happen, and was it allowed". A trace answers the question
/// that comes next: "what was it given, and what came back". Those are different questions with
/// different data-retention consequences, which is why they are different endpoints over different
/// tables rather than one endpoint with a verbosity flag.
///
/// Requires admin.manage, for the same reason the audit query does and one more besides: a trace
/// holds capability arguments, so reading one is reading whatever business data those arguments
/// carried.
/// </summary>
public static class TraceEndpoints
{
    public static IEndpointRouteBuilder MapTraceEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/traces/{correlationId}", GetAsync)
            .WithTags("Traces")
            .WithName("GetTrace")
            .WithSummary("Every recorded step of one request. Requires admin.manage.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    private static async Task<IResult> GetAsync(
        string correlationId,
        HttpContext context,
        IExecutionTraceSink traces,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden(
                    "trace.read_denied",
                    "Reading execution traces requires admin.manage, because a trace contains the "
                    + "arguments a capability was called with.")
                .ToProblem(context);
        }

        var steps = await traces
            .ReadAsync(correlationId, caller.TenantId, cancellationToken)
            .ConfigureAwait(false);

        // An empty result is reported with the reason, because "tracing is off" and "that request
        // had no steps" look identical otherwise - and one of them is a setting the reader can
        // change while the other is a fact about the request.
        return TypedResults.Ok(new
        {
            correlationId,
            tracingEnabled = traces.Enabled,
            steps = steps.Select(step => new
            {
                sequence = step.Sequence,
                kind = step.Kind switch
                {
                    TraceKind.Capability => "capability",
                    TraceKind.Model => "model",
                    _ => "retrieval"
                },
                name = step.Name,
                status = step.Status,
                reasonCode = step.ReasonCode,
                durationMs = step.DurationMs,
                input = step.Input,
                output = step.Output,
                workflowExecutionId = step.WorkflowExecutionId,
                at = step.CreatedAt,
                expiresAt = step.ExpiresAt
            })
        });
    }
}
