using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities;

/// <summary>Outcome of the authorization pass for one capability call.</summary>
public enum AuthorizationOutcome
{
    /// <summary>Execute immediately.</summary>
    Allowed,

    /// <summary>Permitted, but a human must approve before the effect happens.</summary>
    ApprovalRequired
}

/// <summary>
/// Decides whether a capability call may proceed. Every input to this decision comes from the
/// authenticated caller or from static registration metadata - never from the model, and never
/// from the arguments the model produced.
///
/// Ordering is deliberate: the cheapest and most absolute checks run first, so a forbidden call
/// is rejected before it can consume a rate-limit token or reach a resource lookup.
/// </summary>
public sealed class CapabilityAuthorizer
{
    private readonly IOptionsMonitor<SecurityOptions> _security;

    public CapabilityAuthorizer(IOptionsMonitor<SecurityOptions> security) => _security = security;

    /// <param name="allowedCapabilities">
    /// The active workflow declared allow-list. A workflow may only use the capabilities it
    /// declared, so a model that invents a tool name outside its workflow is refused even when the
    /// caller would personally be permitted to use it.
    /// </param>
    public Result<AuthorizationOutcome> Authorize(
        CapabilityDescriptor capability,
        CallerContext caller,
        IReadOnlySet<string>? allowedCapabilities = null)
    {
        var security = _security.CurrentValue;

        // 1. Global allow-list. An empty list means "every registered capability".
        if (security.AllowedCapabilities.Count > 0 &&
            !security.AllowedCapabilities.Contains(capability.Name, StringComparer.Ordinal))
        {
            return Error.Forbidden(
                "capability.not_enabled",
                $"The capability '{capability.Name}' is not enabled in this deployment.");
        }

        // 2. Workflow-scoped allow-list.
        if (allowedCapabilities is not null && !allowedCapabilities.Contains(capability.Name))
        {
            return Error.Forbidden(
                "capability.not_in_workflow",
                $"The capability '{capability.Name}' is not available to the active workflow.");
        }

        // 3. Caller permission.
        if (!caller.Has(capability.RequiredPermission))
        {
            return Error.Forbidden(
                "capability.not_authorized",
                $"You do not have permission to use '{capability.Name}'.");
        }

        // 4. Elevated permission for anything beyond a low-risk write. Holding "order.write" is not
        //    sufficient to perform a high-risk write; that needs a separate, explicit grant.
        if (capability.Risk >= RiskLevel.HighRiskWrite && !caller.Has(Permissions.HighRiskExecute))
        {
            return Error.Forbidden(
                "capability.high_risk_not_authorized",
                $"'{capability.Name}' is a high-risk operation and requires elevated permission.");
        }

        // 5. Approval gate. Configuration may tighten this but never loosen it below the risk level.
        var needsApproval = capability.Risk switch
        {
            RiskLevel.Critical => security.RequireApprovalForCritical,
            RiskLevel.HighRiskWrite => security.RequireApprovalForHighRisk,
            _ => false
        };

        return needsApproval ? AuthorizationOutcome.ApprovalRequired : AuthorizationOutcome.Allowed;
    }
}
