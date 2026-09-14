using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// The workflow queue over PostgreSQL.
///
/// Claiming uses <c>FOR UPDATE SKIP LOCKED</c>, which is the reason this can be a table rather
/// than a queue product. Two workers asking for work at the same moment do not block each other
/// and do not get the same row: the second simply skips the row the first is taking. Without
/// SKIP LOCKED they would serialise on the oldest row and the concurrency setting would be
/// decorative.
///
/// Everything here runs in system context. Claiming crosses tenants by nature - a worker does not
/// know whose run is next until it has one.
/// </summary>
public sealed class WorkflowQueue : IWorkflowQueue
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly IOptionsMonitor<WorkbenchIdentityOptions> _identity;
    private readonly ILogger<WorkflowQueue> _logger;

    public WorkflowQueue(
        IDbContextFactory<WorkbenchDbContext> factory,
        IOptionsMonitor<WorkbenchIdentityOptions> identity,
        ILogger<WorkflowQueue> logger)
    {
        _factory = factory;
        _identity = identity;
        _logger = logger;
    }

    public async Task<ClaimedRun?> ClaimNextAsync(
        string workerId, TimeSpan lease, int maxAttempts, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var expires = now.Add(lease);

        // One statement: select a candidate and claim it atomically. Doing this as a read followed
        // by a write would leave a window in which two workers both saw the same unclaimed row.
        //
        // Two kinds of candidate, and the second is the one that matters:
        //
        //   Pending (0)  - accepted and not started, or handed back on a clean shutdown.
        //   Running (1)  - with a lapsed lease. This is a run whose process died. Without it,
        //                  a crashed run stays Running for ever and is only ever closed out as
        //                  abandoned, which is precisely the behaviour this replaced.
        //
        // WaitingForApproval (2) is deliberately absent. That run is not stuck; it is waiting for
        // a person, which can fairly take days, and reclaiming it would restart work nobody has
        // agreed to yet.
        var claimed = await db.Database
            .SqlQuery<ClaimedRow>($"""
                UPDATE "WorkflowExecutions" AS target
                SET "ClaimedBy" = {workerId},
                    "LeaseExpiresAt" = {expires},
                    "LastHeartbeatAt" = {now},
                    "Attempts" = target."Attempts" + 1,
                    "Status" = 1,
                    "StartedAt" = COALESCE(target."StartedAt", {now})
                WHERE target."Id" = (
                    SELECT candidate."Id"
                    FROM "WorkflowExecutions" AS candidate
                    WHERE candidate."Attempts" < {maxAttempts}
                      AND (
                            (candidate."Status" = 0
                             AND (candidate."ClaimedBy" IS NULL
                                  OR candidate."LeaseExpiresAt" IS NULL
                                  OR candidate."LeaseExpiresAt" < {now}))
                         OR (candidate."Status" = 1
                             AND candidate."LeaseExpiresAt" IS NOT NULL
                             AND candidate."LeaseExpiresAt" < {now})
                          )
                    ORDER BY candidate."CreatedAt"
                    FOR UPDATE SKIP LOCKED
                    LIMIT 1
                )
                RETURNING target."Id"          AS "ExecutionId",
                          target."WorkflowName" AS "WorkflowName",
                          target."Input"        AS "Input",
                          target."TenantId"     AS "TenantId",
                          target."RequestedBy"  AS "RequestedBy",
                          target."CorrelationId" AS "CorrelationId",
                          target."RequestedByRoles" AS "RequestedByRoles",
                          target."Attempts"     AS "Attempts"
                """)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (claimed.Count == 0)
        {
            return null;
        }

        var row = claimed[0];

        return new ClaimedRun(
            row.ExecutionId,
            row.WorkflowName,
            row.Input,
            RebuildCaller(row),
            row.Attempts);
    }

    public async Task<bool> RenewAsync(
        Guid executionId, string workerId, TimeSpan lease, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;

        // Conditional on still holding the claim. If another worker took it after a lapsed lease,
        // this renews nothing and returns false - which the caller treats as "stop", because two
        // workers running the same workflow is the failure a lease exists to prevent.
        var updated = await db.WorkflowExecutions
            .IgnoreQueryFilters()
            .Where(run => run.Id == executionId && run.ClaimedBy == workerId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(run => run.LeaseExpiresAt, now.Add(lease))
                    .SetProperty(run => run.LastHeartbeatAt, now),
                cancellationToken)
            .ConfigureAwait(false);

        return updated > 0;
    }

    public async Task ReleaseAsync(Guid executionId, string workerId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Only a run still in progress goes back on the queue. One that finished while we were
        // shutting down must not be resurrected to Pending by its own cleanup.
        var released = await db.WorkflowExecutions
            .IgnoreQueryFilters()
            .Where(run => run.Id == executionId
                && run.ClaimedBy == workerId
                && run.Status == WorkflowStatus.Running)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(run => run.ClaimedBy, (string?)null)
                    .SetProperty(run => run.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(run => run.Status, WorkflowStatus.Pending),
                cancellationToken)
            .ConfigureAwait(false);

        if (released > 0)
        {
            _logger.LogInformation(
                "Released run {ExecutionId} back to the queue on shutdown.", executionId);
        }
    }

    /// <summary>
    /// Rebuilds the caller from the row.
    ///
    /// Permissions are deliberately re-derived from the stored roles rather than serialised at
    /// enqueue time: a run that resumes after a restart should be authorised by what the role means
    /// now, not by what it meant when the run was accepted.
    /// </summary>
    private CallerContext RebuildCaller(ClaimedRow row)
    {
        var roles = (row.RequestedByRoles ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var mapping = _identity.CurrentValue.RolePermissions;
        var permissions = new HashSet<string>(StringComparer.Ordinal);

        foreach (var role in roles)
        {
            if (mapping.TryGetValue(role, out var granted))
            {
                foreach (var permission in granted)
                {
                    permissions.Add(permission);
                }
            }
        }

        return new CallerContext
        {
            TenantId = row.TenantId,
            UserId = row.RequestedBy,
            CorrelationId = row.CorrelationId,
            Roles = roles,
            Permissions = permissions
        };
    }

    private sealed record ClaimedRow(
        Guid ExecutionId,
        string WorkflowName,
        string Input,
        string TenantId,
        string RequestedBy,
        string CorrelationId,
        string? RequestedByRoles,
        int Attempts);
}
