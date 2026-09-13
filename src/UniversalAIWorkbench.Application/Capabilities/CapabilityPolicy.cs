using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities;

/// <summary>
/// An administrator's stored decision about one capability, for one tenant.
///
/// The governing rule, and the reason this is safe to expose in a UI:
///
///   **A policy can only take access away. It can never grant it.**
///
/// Everything an administrator can do here narrows what the code and configuration already
/// permit. Turning a capability on does not give anyone permission they did not already hold -
/// it only stops taking it away. Restricting to a role does not grant that role anything - it
/// adds a second condition on top of the permission check.
///
/// That asymmetry is what stops this screen from becoming a privilege-escalation tool. If an
/// administrator could type a role into a box and have a capability become available to it, then
/// admin.manage would silently confer every other permission in the system, and the careful
/// role-to-permission mapping underneath would be decoration.
/// </summary>
/// <param name="AllowedRoles">
/// Empty means "no additional restriction" - the permission check alone governs. Non-empty means
/// the caller must ALSO hold one of these roles. It is an intersection, never a union.
/// </param>
public sealed record CapabilityPolicy(
    string CapabilityName,
    bool Enabled,
    IReadOnlyList<string> AllowedRoles,
    string? UpdatedBy = null,
    DateTimeOffset? UpdatedAt = null)
{
    /// <summary>What applies to a capability nobody has configured: available, unrestricted.</summary>
    public static CapabilityPolicy Default(string capabilityName) =>
        new(capabilityName, Enabled: true, AllowedRoles: []);

    public bool IsRestricted => !Enabled || AllowedRoles.Count > 0;
}

/// <summary>
/// Stored capability policies for a tenant.
///
/// Tenant-scoped, because two tenants on one deployment have different ideas about what their
/// people may do, and a global switch would let one of them disable a capability for everybody.
/// </summary>
public interface ICapabilityPolicyStore
{
    Task<IReadOnlyDictionary<string, CapabilityPolicy>> GetAllAsync(
        string tenantId, CancellationToken cancellationToken);

    Task SaveAsync(
        string tenantId, CapabilityPolicy policy, string updatedBy, CancellationToken cancellationToken);
}

/// <summary>
/// Applies stored policy on top of the static authorization decision.
///
/// Separate from <see cref="CapabilityAuthorizer"/> rather than folded into it, because the
/// authorizer is synchronous and decides from the caller and the descriptor alone - properties
/// that cannot fail or go slow. Policy needs the database. Keeping them apart means a policy
/// store that is unavailable cannot take the whole authorization path down with it, and the
/// fallback is explicit: see <see cref="EvaluateAsync"/>.
/// </summary>
public sealed class CapabilityPolicyEvaluator
{
    private readonly ICapabilityPolicyStore _store;
    private readonly ILogger<CapabilityPolicyEvaluator> _logger;

    public CapabilityPolicyEvaluator(
        ICapabilityPolicyStore store,
        ILogger<CapabilityPolicyEvaluator> logger)
    {
        _store = store;
        _logger = logger;
    }

    /// <summary>
    /// Refuses the call when the tenant's policy says the capability is off, or restricted to
    /// roles this caller does not hold.
    ///
    /// A store failure denies rather than allows. That is the uncomfortable choice and it is the
    /// right one: the alternative is that an administrator turns a capability off, the database
    /// hiccups, and the thing they disabled starts running again. A capability that is briefly
    /// unavailable is an outage; one that is briefly un-disabled is a breach of an explicit
    /// instruction.
    /// </summary>
    public async Task<Result> EvaluateAsync(
        CapabilityDescriptor capability, CallerContext caller, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, CapabilityPolicy> policies;

        try
        {
            policies = await _store.GetAllAsync(caller.TenantId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read capability policy for tenant {TenantId}.", caller.TenantId);

            return Error.Dependency(
                "capability.policy_unavailable",
                "Capability settings could not be read, so the call was refused.");
        }

        if (!policies.TryGetValue(capability.Name, out var policy))
        {
            // Unconfigured means unrestricted. Requiring an explicit entry per capability would
            // mean a newly added capability is invisible until somebody remembers to enable it.
            return Result.Success();
        }

        if (!policy.Enabled)
        {
            return Error.Forbidden(
                "capability.disabled_by_policy",
                $"'{capability.Name}' has been turned off for this tenant by an administrator.");
        }

        if (policy.AllowedRoles.Count > 0 &&
            !caller.Roles.Any(role => policy.AllowedRoles.Contains(role, StringComparer.OrdinalIgnoreCase)))
        {
            return Error.Forbidden(
                "capability.role_not_permitted",
                $"'{capability.Name}' is restricted to specific roles for this tenant.");
        }

        return Result.Success();
    }
}
