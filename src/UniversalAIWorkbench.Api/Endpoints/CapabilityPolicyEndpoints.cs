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
/// <param name="Rules">
/// Conditional rules. Always sent in full, never patched: omitting them means "no rules", because
/// a partial update whose absent field means "leave alone" cannot express deleting the last rule.
/// </param>
public sealed record CapabilityPolicyUpdate(
    bool Enabled,
    [property: MaxLength(8)] IReadOnlyList<string> AllowedRoles,
    [property: MaxLength(20)] IReadOnlyList<PolicyRule>? Rules = null);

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
            .WithSummary("Every capability, its policy, and which permissions each role holds.");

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
        Microsoft.Extensions.Options.IOptionsMonitor<UniversalAIWorkbench.Application.Configuration.WorkbenchIdentityOptions> identity,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        // Everyone may see who can do what. Only administrators see the rule details and who
        // changed them: a threshold is worth knowing to somebody trying to stay just under it.
        var canEdit = caller.Has(Permissions.AdminManage);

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
                    arguments = ArgumentNames(capability.InputSchema),
                    policy.Enabled,
                    policy.AllowedRoles,
                    rules = canEdit ? policy.RuleList : [],
                    ruleCount = policy.RuleList.Count,
                    policy.Version,
                    UpdatedBy = canEdit ? policy.UpdatedBy : null,
                    UpdatedAt = canEdit ? policy.UpdatedAt : null,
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
            rolePermissions = identity.CurrentValue.RolePermissions,
            canEdit,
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
        Microsoft.Extensions.Options.IOptionsMonitor<UniversalAIWorkbench.Application.Configuration.WorkbenchIdentityOptions> identity,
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

        // A role list never shuts administrators out. They can always lift a restriction, so
        // excluding them would only lock the person managing it out of their own tenant's tools.
        // Turning a capability off is the way to stop everyone, and it says so.
        if (roles.Count > 0 && !roles.Contains(Roles.Admin, StringComparer.OrdinalIgnoreCase))
        {
            roles.Add(Roles.Admin);
        }

        var rules = update.Rules ?? [];

        // Only roles that can actually approve may be named as approvers. See Validate.
        var canApprove = identity.CurrentValue.RolePermissions
            .Where(pair => pair.Value.Contains(Permissions.HighRiskExecute, StringComparer.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .ToList();

        var invalid = Validate(rules, known, canApprove, ArgumentNames(resolved.Value.Descriptor.InputSchema));

        if (invalid is not null)
        {
            return invalid.ToProblem(context);
        }

        await store.SaveAsync(
            caller.TenantId,
            new CapabilityPolicy(name, update.Enabled, roles, Rules: rules),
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
            rules,
            updatedBy = caller.UserId,
            correlationId = caller.CorrelationId,
        });
    }

    /// <summary>The argument names in a capability's input schema, which rules may test.</summary>
    private static List<string> ArgumentNames(System.Text.Json.JsonElement schema) =>
        schema.ValueKind == System.Text.Json.JsonValueKind.Object
        && schema.TryGetProperty("properties", out var properties)
            ? properties.EnumerateObject().Select(property => property.Name).ToList()
            : [];

    /// <summary>
    /// Refuses a rule set that would not do what its author thinks.
    ///
    /// Every check here guards a rule that is *accepted and inert*. An unknown field never matches,
    /// so a typo produces a rule that sits in the list looking like a restriction and enforces
    /// nothing - which is worse than an error, because somebody reads the screen and concludes the
    /// capability is governed. Rejecting at the edge is the only place this is cheap to catch.
    /// </summary>
    private static Error? Validate(
        IReadOnlyList<PolicyRule> rules,
        IReadOnlyList<string> knownRoles,
        IReadOnlyList<string> rolesThatCanApprove,
        IReadOnlyList<string> arguments)
    {
        string[] fields =
        [
            "argument.", "caller.role", "caller.permission", "time.hour"
        ];

        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Name))
            {
                return Error.Validation(
                    "capability.rule_unnamed",
                    "Every rule needs a name. It is what appears in the audit trail when it applies.");
            }

            if (rule.ApprovalsRequired is < 1 or > 5)
            {
                return Error.Validation(
                    "capability.rule_approvals_out_of_range",
                    $"Rule '{rule.Name}' asks for {rule.ApprovalsRequired} approvers. It must be between 1 and 5.");
            }

            if (rule.Effect == PolicyEffect.Escalate
                && (rule.ApproverRole is null
                    || !knownRoles.Contains(rule.ApproverRole, StringComparer.OrdinalIgnoreCase)))
            {
                return Error.Validation(
                    "capability.rule_approver_role",
                    $"Rule '{rule.Name}' escalates but names no known approver role. "
                    + $"Valid roles: {string.Join(", ", knownRoles)}.");
            }

            // A role that cannot approve anything would produce a request nobody is able to
            // decide: the run waits until it expires, and the queue shows an action that looks
            // one click from done. Found by writing exactly that rule and watching a run strand
            // itself - deciding approvals needs highrisk.execute, which most roles do not have.
            if (rule.ApproverRole is { Length: > 0 } approver
                && !rolesThatCanApprove.Contains(approver, StringComparer.OrdinalIgnoreCase))
            {
                return Error.Validation(
                    "capability.rule_approver_cannot_approve",
                    $"Rule '{rule.Name}' names '{approver}' as approver, but that role may not decide "
                    + "approvals, so nobody could ever action the request. Roles that can approve: "
                    + $"{string.Join(", ", rolesThatCanApprove)}.");
            }

            foreach (var condition in rule.Conditions)
            {
                if (!fields.Any(field =>
                        condition.Field.StartsWith(field, StringComparison.OrdinalIgnoreCase)))
                {
                    return Error.Validation(
                        "capability.rule_unknown_field",
                        $"Rule '{rule.Name}' tests '{condition.Field}', which nothing supplies, so the "
                        + "rule would never apply. Use argument.<name>, caller.role, caller.permission "
                        + "or time.hour.");
                }

                if (condition.Field.StartsWith("argument.", StringComparison.OrdinalIgnoreCase)
                    && !arguments.Contains(condition.Field["argument.".Length..], StringComparer.Ordinal))
                {
                    return Error.Validation(
                        "capability.rule_unknown_argument",
                        $"Rule '{rule.Name}' tests '{condition.Field}', which this capability does not "
                        + $"take, so the rule would never apply. It takes: {string.Join(", ", arguments)}.");
                }
            }
        }

        return null;
    }
}
