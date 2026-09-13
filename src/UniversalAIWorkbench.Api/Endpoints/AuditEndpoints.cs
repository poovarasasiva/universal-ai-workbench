using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// Read access to the audit trail.
///
/// An audit trail nobody can query is a write-only log, and the people who most need it - someone
/// establishing what actually happened during an incident - are exactly the people who should not
/// be reduced to reading database tables by hand.
///
/// Returns metadata only: who, what capability, what risk, what outcome. Never arguments or
/// results, which is the same rule the audit writer follows. Putting customer data into an audit
/// record makes it outlive the retention policy of the system it came from.
/// </summary>
public static class AuditEndpoints
{
    private const int MaxPageSize = 200;

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/audit", QueryAsync)
            .WithTags("Audit")
            .WithName("QueryAudit")
            .WithSummary("Queries the audit trail. Requires admin.manage.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    private static async Task<IResult> QueryAsync(
        [FromQuery] string? correlationId,
        [FromQuery] string? tool,
        [FromQuery] int? limit,
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            // Reading the audit trail is a privileged act in its own right: it reveals which
            // capabilities exist, who used them, and when.
            return Error.Forbidden("audit.not_authorized", "You may not read the audit trail.")
                .ToProblem(context);
        }

        var query = db.AuditRecords.AsNoTracking();

        // The audit table is deliberately not tenant-filtered at the context level, so that
        // cross-tenant abuse stays visible to the people responsible for detecting it. Scoping is
        // therefore applied explicitly here instead of being inherited.
        query = query.Where(record => record.TenantId == caller.TenantId);

        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            query = query.Where(record => record.CorrelationId == correlationId);
        }

        if (!string.IsNullOrWhiteSpace(tool))
        {
            query = query.Where(record => record.Tool == tool);
        }

        var take = Math.Clamp(limit ?? 50, 1, MaxPageSize);

        var entries = await query
            .OrderByDescending(record => record.TimestampUtc)
            .Take(take)
            .Select(record => new
            {
                record.CorrelationId,
                record.UserId,
                record.Action,
                record.Tool,
                risk = record.Risk.ToString(),
                record.Result,
                record.ReasonCode,
                record.TimestampUtc
            })
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new
        {
            entries,
            count = entries.Count,
            correlationId = caller.CorrelationId
        });
    }
}
