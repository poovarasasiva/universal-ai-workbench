using UniversalAIWorkbench.Application.Persistence;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Ambient tenant for the current scope, set once per request from the authenticated identity.
///
/// It is write-once: an attempt to change the tenant mid-scope is a bug or an attack, and either
/// way must not silently succeed. Making it throw means a confused-deputy mistake surfaces during
/// development rather than as a cross-tenant read in production.
/// </summary>
public sealed class TenantProvider : ITenantProvider
{
    private string? _tenantId;
    private bool _assigned;

    public string? TenantId => _tenantId;

    public void Assign(string tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        if (_assigned && !string.Equals(_tenantId, tenantId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The tenant for this scope has already been assigned and cannot be changed.");
        }

        _tenantId = tenantId;
        _assigned = true;
    }

    /// <summary>
    /// Enters system context, where no tenant filter applies. Reserved for migrations, seeding and
    /// administrative jobs - never reachable from a request path.
    /// </summary>
    public void AssignSystemContext()
    {
        _tenantId = null;
        _assigned = true;
    }
}
