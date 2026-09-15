using System.Text.Json;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities;

/// <summary>
/// What a rule does when it matches.
///
/// Ordered by strictness, deliberately and load-bearingly. The evaluator takes the **strictest**
/// effect among matching rules, and "strictest" is defined by this enum's order - so adding a value
/// in the wrong place would silently change what a policy set means.
/// </summary>
// Serialised by name, not by ordinal. The ordering below is meaningful and may need to change;
// stored or transmitted numbers would silently re-point every existing rule if it ever did.
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum PolicyEffect
{
    /// <summary>
    /// Permit, without loosening anything.
    ///
    /// This is the one that needs care. `Allow` cannot grant what the authorizer refused - it only
    /// declines to add a restriction. A rule saying "allow refunds under 100" does not let somebody
    /// without the permission issue one; it says this rule has no objection.
    /// </summary>
    Allow = 0,

    /// <summary>A person must approve before the effect happens.</summary>
    RequireApproval = 1,

    /// <summary>Approval, and it must come from somebody holding a named role.</summary>
    Escalate = 2,

    /// <summary>Refuse outright.</summary>
    Deny = 3
}

/// <summary>How a rule compares a value.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum PolicyOperator
{
    Equals = 0,
    NotEquals = 1,
    GreaterThan = 2,
    LessThan = 3,
    Contains = 4,

    /// <summary>The caller holds this role, or this permission, depending on the field.</summary>
    Has = 5
}

/// <summary>
/// One condition on one field.
/// </summary>
/// <param name="Field">
/// A path: <c>argument.amount</c>, <c>caller.role</c>, <c>caller.permission</c>, <c>time.hour</c>,
/// or <c>data.classification</c>.
///
/// Arguments are readable here even though they came from a model, which needs saying plainly: the
/// rule is not trusting them, it is *constraining* them. A model that inflates an amount to dodge a
/// threshold makes the condition match harder, not less.
/// </param>
public sealed record PolicyCondition(string Field, PolicyOperator Operator, string Value);

/// <summary>
/// One rule: when all of these conditions hold, apply this effect.
/// </summary>
/// <param name="ApproverRole">Required for <see cref="PolicyEffect.Escalate"/>.</param>
/// <param name="ApprovalsRequired">
/// How many distinct people must approve. More than one is the "large refund needs two managers"
/// case, and they must be different people - a single approver approving twice is one opinion.
/// </param>
/// <param name="TimeoutAction">
/// What happens if nobody decides in time. **Never approve** - a timeout is an absence of a
/// decision, and treating silence as consent is how an unattended queue becomes an approval
/// rubber stamp.
/// </param>
public sealed record PolicyRule(
    string Name,
    IReadOnlyList<PolicyCondition> Conditions,
    PolicyEffect Effect,
    string? ApproverRole = null,
    int ApprovalsRequired = 1,
    PolicyTimeoutAction TimeoutAction = PolicyTimeoutAction.Reject);

/// <summary>What to do with an approval nobody answered.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum PolicyTimeoutAction
{
    /// <summary>Refuse. The default, and the only safe one for an unattended queue.</summary>
    Reject = 0,

    /// <summary>Ask somebody more senior instead.</summary>
    Escalate = 1,

    /// <summary>Abandon the run.</summary>
    Cancel = 2

    // There is deliberately no Approve. A timeout is the absence of a decision, and a policy that
    // could turn silence into consent would make an unattended queue into a rubber stamp - which is
    // exactly the failure an approval gate exists to prevent.
}

/// <summary>
/// The rules for one tenant and capability, with a version.
/// </summary>
/// <param name="Version">
/// Incremented on every save and recorded in a run's provenance, so an audited decision can be
/// traced to the rules that were in force when it was made. Without it, "why was this approved?"
/// is answered by whatever the rules say today.
/// </param>
public sealed record PolicyRuleSet(
    string CapabilityName,
    IReadOnlyList<PolicyRule> Rules,
    int Version = 1);

/// <summary>What the rules concluded.</summary>
public sealed record PolicyDecision(
    PolicyEffect Effect,
    string? Reason = null,
    string? ApproverRole = null,
    int ApprovalsRequired = 1,
    PolicyTimeoutAction TimeoutAction = PolicyTimeoutAction.Reject,
    IReadOnlyList<string>? MatchedRules = null);

/// <summary>
/// Evaluates policy rules over a call that the authorizer has already permitted.
///
/// **Monotonic by construction.** This runs *after* `CapabilityAuthorizer`, which is the absolute
/// floor, and it can only make the outcome stricter. There is no code path by which a rule turns a
/// refusal into a permission or removes an approval requirement the risk level already imposed.
///
/// That property is the whole design, because policy is configuration and configuration is what
/// somebody edits when a call keeps getting refused. A rule engine that could loosen the floor would
/// be a floor with an override written next to it - and the override would be reached by the person
/// most motivated to get past the gate.
///
/// It is enforced two ways: the strictest matching effect wins, and <c>Apply</c> takes the stricter
/// of the incoming outcome and the rules' conclusion. A property test drives random rule sets at
/// random calls and asserts the result is never looser than the input.
/// </summary>
public static class PolicyRuleEvaluator
{
    /// <summary>
    /// The strictest effect among matching rules, or Allow when none match.
    ///
    /// Strictest rather than first-match, so rule order cannot change the outcome. Order-dependent
    /// policy is how a rule added at the bottom of a list quietly stops mattering.
    /// </summary>
    public static PolicyDecision Evaluate(
        PolicyRuleSet rules, JsonElement arguments, CallerContext caller, DateTimeOffset now)
    {
        PolicyDecision? strictest = null;
        var matched = new List<string>();

        foreach (var rule in rules.Rules)
        {
            if (!Matches(rule, arguments, caller, now))
            {
                continue;
            }

            matched.Add(rule.Name);

            var decision = new PolicyDecision(
                rule.Effect,
                $"Rule '{rule.Name}' applies.",
                rule.ApproverRole,
                Math.Max(1, rule.ApprovalsRequired),
                rule.TimeoutAction);

            if (strictest is null || decision.Effect > strictest.Effect)
            {
                strictest = decision;
            }
            else if (decision.Effect == strictest.Effect)
            {
                // Same effect from two rules: take the stricter details. Two rules both requiring
                // approval, one asking for two approvers, means two approvers.
                strictest = strictest with
                {
                    ApprovalsRequired = Math.Max(strictest.ApprovalsRequired, decision.ApprovalsRequired),
                    ApproverRole = strictest.ApproverRole ?? decision.ApproverRole
                };
            }
        }

        return (strictest ?? new PolicyDecision(PolicyEffect.Allow)) with { MatchedRules = matched };
    }

    /// <summary>
    /// Combines a decision with the outcome the authorizer already reached, taking the stricter.
    ///
    /// The second half of the monotonicity guarantee. Even a policy set that somehow concluded
    /// `Allow` cannot turn an `ApprovalRequired` from the risk level into an immediate execution.
    /// </summary>
    public static Result<AuthorizationOutcome> Apply(
        AuthorizationOutcome floor, PolicyDecision decision)
    {
        if (decision.Effect == PolicyEffect.Deny)
        {
            return Error.Forbidden(
                "capability.policy_denied",
                decision.Reason ?? "A policy rule refuses this call.");
        }

        // Approval is required if the floor says so OR the rules do. Never only if both.
        var needsApproval =
            floor == AuthorizationOutcome.ApprovalRequired
            || decision.Effect is PolicyEffect.RequireApproval or PolicyEffect.Escalate;

        return needsApproval ? AuthorizationOutcome.ApprovalRequired : AuthorizationOutcome.Allowed;
    }

    private static bool Matches(
        PolicyRule rule, JsonElement arguments, CallerContext caller, DateTimeOffset now)
    {
        // Every condition, not any. A rule with no conditions matches everything, which is a
        // legitimate way to say "this capability always needs approval here".
        return rule.Conditions.All(condition => Matches(condition, arguments, caller, now));
    }

    private static bool Matches(
        PolicyCondition condition, JsonElement arguments, CallerContext caller, DateTimeOffset now)
    {
        var (source, field) = Split(condition.Field);

        return source switch
        {
            "argument" => MatchesArgument(condition, arguments, field),
            "caller" => MatchesCaller(condition, caller, field),
            "time" => MatchesTime(condition, now, field),

            // An unknown field never matches, rather than matching vacuously. A typo in a rule must
            // not make it apply to everything - the direction of that mistake decides whether a
            // misspelled policy is inert or catastrophic.
            _ => false
        };
    }

    private static bool MatchesArgument(
        PolicyCondition condition, JsonElement arguments, string field)
    {
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty(field, out var value))
        {
            // A rule about an argument the call did not supply does not match. It also cannot be
            // used to dodge a stricter rule, because effects combine by strictness rather than by
            // first match.
            return false;
        }

        return condition.Operator switch
        {
            PolicyOperator.GreaterThan => Numeric(value, out var number)
                && double.TryParse(condition.Value, out var limit) && number > limit,

            PolicyOperator.LessThan => Numeric(value, out var number)
                && double.TryParse(condition.Value, out var limit) && number < limit,

            PolicyOperator.Equals => string.Equals(
                Text(value), condition.Value, StringComparison.OrdinalIgnoreCase),

            PolicyOperator.NotEquals => !string.Equals(
                Text(value), condition.Value, StringComparison.OrdinalIgnoreCase),

            PolicyOperator.Contains => Text(value)
                .Contains(condition.Value, StringComparison.OrdinalIgnoreCase),

            _ => false
        };
    }

    private static bool MatchesCaller(PolicyCondition condition, CallerContext caller, string field)
    {
        var values = field switch
        {
            "role" => caller.Roles,
            "permission" => caller.Permissions,
            _ => null
        };

        if (values is null)
        {
            return false;
        }

        return condition.Operator switch
        {
            PolicyOperator.Has or PolicyOperator.Equals =>
                values.Contains(condition.Value),

            PolicyOperator.NotEquals => !values.Contains(condition.Value),

            _ => false
        };
    }

    private static bool MatchesTime(PolicyCondition condition, DateTimeOffset now, string field)
    {
        if (field != "hour" || !int.TryParse(condition.Value, out var hour))
        {
            return false;
        }

        // UTC, deliberately. A policy that depended on the server's local zone would mean the same
        // rule behaved differently after a deployment moved region.
        var current = now.UtcDateTime.Hour;

        return condition.Operator switch
        {
            PolicyOperator.GreaterThan => current > hour,
            PolicyOperator.LessThan => current < hour,
            PolicyOperator.Equals => current == hour,
            PolicyOperator.NotEquals => current != hour,
            _ => false
        };
    }

    private static (string Source, string Field) Split(string path)
    {
        var parts = path.Split('.', 2);
        return parts.Length == 2 ? (parts[0], parts[1]) : (path, string.Empty);
    }

    private static bool Numeric(JsonElement value, out double number)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetDouble(out number);
        }

        // A number sent as a string still compares as a number. Models produce both, and a rule
        // about an amount should not stop applying because the value arrived quoted.
        return double.TryParse(Text(value), out number);
    }

    private static string Text(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
}
