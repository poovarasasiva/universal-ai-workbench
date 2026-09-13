using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <param name="AllowedRoles">
/// Empty means no additional restriction. Non-empty narrows access to callers holding one of
/// these roles, on top of the permission they already need.
/// </param>
public sealed record CapabilityPolicyUpdate(
    bool Enabled,
    [property: MaxLength(8)] IReadOnlyList<string> AllowedRoles);

/// <summary>
/// Administration of capability policy: which capabilities a tenant has switched off, and which
/// roles a capability is narrowed to.
///
/// Every route here needs admin.manage, which is the same grant that reads the audit trail. That
/// is deliberate - deciding what the platform may do and being able to see what it did belong
/// together, and splitting them lets someone change the rules without being accountable for the
/// change.
///
/// This surface can only narrow access. There is no route that grants a permission, because
/// admin.manage would then silently confer every other permission in the system.
/// </summary>
public static class CapabilityPolicyEndpoints
{
    public static IEndpointRouteBuilder MapCapabilityPolicyEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/capabilities/policies")
            .WithTags("Capabilities")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapGet("/", ListAsync)
            .WithName("ListCapabilityPolicies")
            .WithSummary("Every registered capability with the tenant's policy for it.");

        group.MapPut("/{name}", UpdateAsync)
            .WithName("UpdateCapabilityPolicy")
            .WithSummary("Turns a capability on or off, or narrows it to roles.");

        return routes;
    }

    /// <summary>
    /// Returns every registered capability with its policy, rather than only the configured ones.
    ///
    /// An administration screen has to show what exists, not what somebody has already touched -
    /// a capability nobody has configured is exactly the one most worth seeing.
    /// </summary>
    private static async Task<IResult> ListAsync(
        HttpContext context,
        CapabilityRegistry registry,
        ICapabilityPolicyStore store,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden(
                    "capability.policy_not_authorized", "You may not read capability settings.")
                .ToProblem(context);
        }

        var policies = await store.GetAllAsync(caller.TenantId, cancellationToken);

        var rows = registry.Descriptors
            .Select(capability =>
            {
                var policy = policies.GetValueOrDefault(capability.Name)
                    ?? CapabilityPolicy.Default(capability.Name);

                return new
                {
                    capability.Name,
                    capability.Description,
                    risk = capability.Risk.ToString(),
                    capability.RequiredPermission,
                    requiresApproval = capability.Risk >= RiskLevel.HighRiskWrite,
                    capability.ExposeViaMcp,
                    policy.Enabled,
                    policy.AllowedRoles,
                    policy.UpdatedBy,
                    policy.UpdatedAt,
                    // Whether anything has been stored, so the UI can distinguish "left at the
                    // default" from "deliberately set to the same values".
                    configured = policies.ContainsKey(capability.Name),
                };
            })
            .OrderBy(row => row.Name, StringComparer.Ordinal)
            .ToList();

        return TypedResults.Ok(new
        {
            capabilities = rows,
            // The roles that can be assigned, so the UI offers a closed set rather than a free
            // text box: a typo in a role name would silently restrict a capability to nobody.
            roles = new[] { Roles.Viewer, Roles.User, Roles.Support, Roles.Analyst, Roles.Admin },
            correlationId = caller.CorrelationId,
        });
    }

    private static async Task<IResult> UpdateAsync(
        string name,
        [FromBody] CapabilityPolicyUpdate update,
        HttpContext context,
        CapabilityRegistry registry,
        ICapabilityPolicyStore store,
        IAuditSink audit,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden(
                    "capability.policy_not_authorized", "You may not change capability settings.")
                .ToProblem(context);
        }

        // The capability must exist. Storing policy for a name nobody registered would create a
        // row that never applies to anything and reads, later, as a setting that is being ignored.
        var resolved = registry.Resolve(name);

        if (!resolved.IsSuccess)
        {
            return resolved.Error!.ToProblem(context);
        }

        var known = new[] { Roles.Viewer, Roles.User, Roles.Support, Roles.Analyst, Roles.Admin };

        var roles = (update.AllowedRoles ?? [])
            .Select(role => role.Trim())
            .Where(role => role.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // An unknown role name would restrict the capability to nobody while looking like a
        // deliberate narrowing - a configuration mistake that presents as a permissions bug.
        var unknown = roles.Where(role => !known.Contains(role, StringComparer.OrdinalIgnoreCase)).ToList();

        if (unknown.Count > 0)
        {
            return Error.Validation(
                    "capability.unknown_role",
                    $"Unknown role(s): {string.Join(", ", unknown)}. Valid roles: {string.Join(", ", known)}.")
                .ToProblem(context);
        }

        await store.SaveAsync(
            caller.TenantId,
            new CapabilityPolicy(name, update.Enabled, roles),
            caller.UserId,
            cancellationToken);

        // Audited like any other administrative act. A change to what the platform may do belongs
        // in the same append-only record as the things it did.
        await audit.WriteAsync(
            new AuditEntry
            {
                CorrelationId = caller.CorrelationId,
                TenantId = caller.TenantId,
                UserId = caller.UserId,
                Action = "capability.policy_changed",
                Resource = name,
                Tool = name,
                Risk = RiskLevel.HighRiskWrite,
                Result = "succeeded",
                TimestampUtc = DateTimeOffset.UtcNow,
                ReasonCode = update.Enabled
                    ? (roles.Count > 0 ? $"restricted:{string.Join('|', roles)}" : "enabled")
                    : "disabled",
            },
            cancellationToken);

        return TypedResults.Ok(new
        {
            name,
            update.Enabled,
            allowedRoles = roles,
            updatedBy = caller.UserId,
            correlationId = caller.CorrelationId,
        });
    }
}
