using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Capability policy over PostgreSQL, with a short in-memory cache.
///
/// The cache exists because this is read on the authorization path: every capability call would
/// otherwise mean a database round trip before anything happens, and a chat turn makes several.
/// Five seconds is short enough that an administrator turning something off sees it take effect
/// while they are still looking at the screen, and long enough that a burst of tool calls in one
/// conversation reads the table once.
///
/// A save invalidates its tenant's entry immediately, so the only window where a stale policy can
/// be used is one where nobody has changed anything.
/// </summary>
public sealed class CapabilityPolicyStore : ICapabilityPolicyStore
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly IMemoryCache _cache;

    public CapabilityPolicyStore(IDbContextFactory<WorkbenchDbContext> factory, IMemoryCache cache)
    {
        _factory = factory;
        _cache = cache;
    }

    public async Task<IReadOnlyDictionary<string, CapabilityPolicy>> GetAllAsync(
        string tenantId, CancellationToken cancellationToken)
    {
        var key = CacheKey(tenantId);

        if (_cache.TryGetValue(key, out IReadOnlyDictionary<string, CapabilityPolicy>? cached) && cached is not null)
        {
            return cached;
        }

        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Scoped by the tenant passed in, never by ambient context - this runs during
        // authorization, where the ambient tenant may be something else entirely.
        var records = await db.CapabilityPolicies
            .AsNoTracking()
            .Where(record => record.TenantId == tenantId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var policies = records.ToDictionary(
            record => record.CapabilityName,
            ToPolicy,
            StringComparer.Ordinal);

        _cache.Set(key, (IReadOnlyDictionary<string, CapabilityPolicy>)policies, CacheFor);

        return policies;
    }

    public async Task SaveAsync(
        string tenantId, CapabilityPolicy policy, string updatedBy, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var existing = await db.CapabilityPolicies
            .FirstOrDefaultAsync(
                record => record.TenantId == tenantId && record.CapabilityName == policy.CapabilityName,
                cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            db.CapabilityPolicies.Add(new CapabilityPolicyRecord
            {
                TenantId = tenantId,
                CapabilityName = policy.CapabilityName,
                Enabled = policy.Enabled,
                AllowedRoles = string.Join(',', policy.AllowedRoles),
                UpdatedBy = updatedBy,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existing.Enabled = policy.Enabled;
            existing.AllowedRoles = string.Join(',', policy.AllowedRoles);
            existing.UpdatedBy = updatedBy;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Evicted after the write commits, not before: clearing first would let a concurrent read
        // repopulate the cache from the pre-change state and hold it for the full interval.
        _cache.Remove(CacheKey(tenantId));
    }

    private static string CacheKey(string tenantId) => $"capability-policy:{tenantId}";

    private static CapabilityPolicy ToPolicy(CapabilityPolicyRecord record) => new(
        record.CapabilityName,
        record.Enabled,
        record.AllowedRoles
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        record.UpdatedBy,
        record.UpdatedAt);
}
