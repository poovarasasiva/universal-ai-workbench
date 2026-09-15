using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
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

    private static readonly JsonSerializerOptions SerialiserOptions = new()
    {
        // Stored as names rather than numbers. PolicyEffect is ordered by strictness, so a stored
        // ordinal would silently re-point every existing rule if a value were ever inserted.
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<CapabilityPolicyStore> _logger;

    public CapabilityPolicyStore(
        IDbContextFactory<WorkbenchDbContext> factory,
        IMemoryCache cache,
        ILogger<CapabilityPolicyStore> logger)
    {
        _factory = factory;
        _cache = cache;
        _logger = logger;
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
                RulesJson = Serialise(policy.RuleList),
                Version = 1,
                UpdatedBy = updatedBy,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
        }
        else
        {
            existing.Enabled = policy.Enabled;
            existing.AllowedRoles = string.Join(',', policy.AllowedRoles);
            existing.RulesJson = Serialise(policy.RuleList);

            // The version is the store's to assign, not the caller's. Taking it from the request
            // would let a client hold it still across an edit, and a provenance record pointing at
            // a version whose contents changed underneath is worse than no version at all.
            existing.Version++;
            existing.UpdatedBy = updatedBy;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Evicted after the write commits, not before: clearing first would let a concurrent read
        // repopulate the cache from the pre-change state and hold it for the full interval.
        _cache.Remove(CacheKey(tenantId));
    }

    private static string CacheKey(string tenantId) => $"capability-policy:{tenantId}";

    private static string Serialise(IReadOnlyList<PolicyRule> rules) =>
        rules.Count == 0 ? string.Empty : JsonSerializer.Serialize(rules, SerialiserOptions);

    /// <summary>
    /// Reads a stored rule set, treating unreadable JSON as "no rules".
    ///
    /// The alternative - throwing - would take the tenant's whole policy read down, and the
    /// evaluator denies on a store failure. One malformed row would then disable every capability
    /// for that tenant. Dropping the rules is a real loss of restriction, so it is logged loudly
    /// rather than swallowed, but the switch and the role list above still apply.
    /// </summary>
    private IReadOnlyList<PolicyRule> Deserialise(string json, string capabilityName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<PolicyRule>>(json, SerialiserOptions) ?? [];
        }
        catch (JsonException ex)
        {
            _logger.LogError(
                ex,
                "Policy rules for '{Capability}' could not be read and were ignored. Restrictions "
                + "those rules expressed are NOT being applied.",
                capabilityName);

            return [];
        }
    }

    private CapabilityPolicy ToPolicy(CapabilityPolicyRecord record) => new(
        record.CapabilityName,
        record.Enabled,
        record.AllowedRoles
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        record.UpdatedBy,
        record.UpdatedAt,
        Deserialise(record.RulesJson, record.CapabilityName),
        record.Version);
}
