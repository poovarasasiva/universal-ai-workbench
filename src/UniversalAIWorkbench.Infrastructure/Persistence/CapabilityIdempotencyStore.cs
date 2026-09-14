using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Per-run capability idempotency over PostgreSQL.
///
/// The unique index does the real work. Two workers briefly overlapping on the same run - which a
/// lease makes rare and does not make impossible - both check, both find nothing, and both try to
/// record. The database settles it: one insert wins, the other violates the index and is told so,
/// and the loser treats that as "somebody else did this" rather than as a failure.
///
/// A check-then-act without that index would be a race that shows up as a duplicated write under
/// exactly the conditions this exists to protect.
/// </summary>
public sealed class CapabilityIdempotencyStore : ICapabilityIdempotencyStore
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly ILogger<CapabilityIdempotencyStore> _logger;

    public CapabilityIdempotencyStore(
        IDbContextFactory<WorkbenchDbContext> factory,
        ILogger<CapabilityIdempotencyStore> logger)
    {
        _factory = factory;
        _logger = logger;
    }

    public async Task<string?> FindAsync(
        Guid workflowExecutionId,
        string tenantId,
        string capabilityName,
        string argumentsHash,
        CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var existing = await db.CapabilityExecutions
            .AsNoTracking()
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                record => record.WorkflowExecutionId == workflowExecutionId
                    && record.TenantId == tenantId
                    && record.CapabilityName == capabilityName
                    && record.ArgumentsHash == argumentsHash,
                cancellationToken)
            .ConfigureAwait(false);

        // An empty result is still a result: it means the capability ran and returned nothing.
        // Returning null for it would let the call happen a second time.
        return existing is null ? null : existing.Result ?? string.Empty;
    }

    public async Task<bool> RecordAsync(
        Guid workflowExecutionId,
        string tenantId,
        string capabilityName,
        string argumentsHash,
        string? result,
        CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        db.CapabilityExecutions.Add(new CapabilityExecution
        {
            TenantId = tenantId,
            WorkflowExecutionId = workflowExecutionId,
            CapabilityName = capabilityName,
            ArgumentsHash = argumentsHash,
            Result = result
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Somebody else recorded the identical call first. Not an error: it is the index doing
            // precisely the job it exists for.
            _logger.LogInformation(
                "Capability {Capability} was already recorded for run {Run}; treating as a duplicate.",
                capabilityName, workflowExecutionId);

            return false;
        }
    }

    /// <summary>
    /// PostgreSQL reports a unique violation as SQLSTATE 23505.
    ///
    /// Matched on the code rather than the message, which is localised and reworded between
    /// versions - a string match here would fail silently on a server nobody expected.
    /// </summary>
    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is Npgsql.PostgresException { SqlState: "23505" };
}
