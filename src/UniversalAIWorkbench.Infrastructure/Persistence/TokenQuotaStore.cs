using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Application.Quotas;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Token accounting over PostgreSQL.
///
/// Uses its own DbContext from the factory rather than the request-scoped one, for the same reason
/// the audit sink does: this runs inside the model pipeline, in the middle of whatever unit of work
/// the caller has open, and usage must be recorded whether or not that unit of work commits. A
/// tenant whose request failed still spent the tokens.
/// </summary>
public sealed class TokenQuotaStore : ITokenQuotaStore
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;

    public TokenQuotaStore(IDbContextFactory<WorkbenchDbContext> factory) => _factory = factory;

    public async Task<long> GetUsedAsync(
        string tenantId, DateOnly day, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Scoped by the tenant passed in, never by ambient context. The quota check runs where the
        // ambient tenant may be something else entirely, and a filter that quietly returned zero
        // would hand out an unlimited budget.
        // A SUM over the tenant's users rather than one column, since the row is now per user.
        // Still a handful of rows on the key's leading columns.
        return await db.TokenUsage
            .AsNoTracking()
            .Where(record => record.TenantId == tenantId && record.UsageDate == day)
            .SumAsync(record => (long?)record.TotalTokens, cancellationToken)
            .ConfigureAwait(false) ?? 0;
    }

    /// <summary>What the tenant has spent today, and what one user of it has.</summary>
    public async Task<(decimal Tenant, decimal User)> GetSpendAsync(
        string tenantId, string userId, DateOnly day, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await db.TokenUsage
            .AsNoTracking()
            .Where(record => record.TenantId == tenantId && record.UsageDate == day)
            .Select(record => new { record.UserId, record.Cost })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return (
            rows.Sum(row => row.Cost),
            rows.Where(row => row.UserId == userId).Sum(row => row.Cost));
    }

    /// <summary>
    /// Adds usage in one statement.
    ///
    /// An upsert rather than read-modify-write, because several model calls for one tenant run
    /// concurrently and a lost update is a tenant quietly getting more than its budget. ON CONFLICT
    /// makes the increment atomic at the database, which is the only place that can see all of
    /// them.
    /// </summary>
    public async Task AddAsync(
        string tenantId,
        string userId,
        DateOnly day,
        long inputTokens,
        long outputTokens,
        decimal cost,
        CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
             INSERT INTO "TokenUsage" ("TenantId", "UserId", "UsageDate", "InputTokens", "OutputTokens", "TotalTokens", "Cost", "UpdatedAt")
             VALUES ({tenantId}, {userId}, {day}, {inputTokens}, {outputTokens}, {inputTokens + outputTokens}, {cost}, {DateTimeOffset.UtcNow})
             ON CONFLICT ("TenantId", "UserId", "UsageDate") DO UPDATE SET
                 "InputTokens" = "TokenUsage"."InputTokens" + EXCLUDED."InputTokens",
                 "OutputTokens" = "TokenUsage"."OutputTokens" + EXCLUDED."OutputTokens",
                 "TotalTokens" = "TokenUsage"."TotalTokens" + EXCLUDED."TotalTokens",
                 "Cost" = "TokenUsage"."Cost" + EXCLUDED."Cost",
                 "UpdatedAt" = EXCLUDED."UpdatedAt"
             """,
            cancellationToken).ConfigureAwait(false);
    }
}
