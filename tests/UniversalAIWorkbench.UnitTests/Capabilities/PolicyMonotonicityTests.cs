using System.Text.Json;
using FluentAssertions;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Capabilities;

/// <summary>
/// Policy rules can only make a decision stricter.
///
/// This is the property the whole rule engine rests on. Policy is configuration, and configuration
/// is what somebody edits when a call keeps getting refused - so a rule engine that could loosen the
/// authorizer's floor would be a floor with an override written next to it, reachable by exactly the
/// person most motivated to get past the gate.
///
/// Asserted over random rule sets rather than chosen examples, because the failure would not be a
/// rule somebody wrote deliberately. It would be an interaction between two rules nobody considered
/// together.
/// </summary>
public class PolicyMonotonicityTests
{
    private const int Trials = 2_000;

    [Fact]
    public void RandomRulesNeverLoosenTheAuthorizersFloor()
    {
        var random = new Random(20260915);

        for (var trial = 0; trial < Trials; trial++)
        {
            var rules = RandomRuleSet(random);
            var arguments = RandomArguments(random);
            var caller = RandomCaller(random);

            foreach (var floor in new[]
                     {
                         AuthorizationOutcome.Allowed,
                         AuthorizationOutcome.ApprovalRequired
                     })
            {
                var decision = PolicyRuleEvaluator.Evaluate(
                    rules, arguments, caller, DateTimeOffset.UtcNow);

                var result = PolicyRuleEvaluator.Apply(floor, decision);

                // The case that matters. A call the risk level says needs a human must never come
                // back executable, whatever the rules say. A refusal is fine - that is stricter.
                if (floor == AuthorizationOutcome.ApprovalRequired && result.IsSuccess)
                {
                    result.Value.Should().Be(
                        AuthorizationOutcome.ApprovalRequired,
                        "approval required by the floor cannot be removed by a rule");
                }
            }
        }
    }

    [Fact]
    public void AnAllowRuleCannotRemoveAnApprovalRequirement()
    {
        // The single most tempting mistake: reading Allow as "permit immediately". It means only
        // that this rule has no objection.
        var rules = new PolicyRuleSet("cancel_order",
            [new PolicyRule("always", [], PolicyEffect.Allow)]);

        var decision = PolicyRuleEvaluator.Evaluate(
            rules, Arguments("{}"), Caller(), DateTimeOffset.UtcNow);

        var result = PolicyRuleEvaluator.Apply(AuthorizationOutcome.ApprovalRequired, decision);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(AuthorizationOutcome.ApprovalRequired);
    }

    [Fact]
    public void TheStrictestMatchingRuleWinsRegardlessOfOrder()
    {
        // Order-independent on purpose. A first-match engine means a rule added at the bottom of a
        // list quietly stops mattering, which is the sort of thing nobody notices until an audit.
        var lenient = new PolicyRule("lenient", [], PolicyEffect.Allow);
        var strict = new PolicyRule("strict", [], PolicyEffect.Deny);

        var forwards = PolicyRuleEvaluator.Evaluate(
            new PolicyRuleSet("x", [lenient, strict]), Arguments("{}"), Caller(), DateTimeOffset.UtcNow);

        var backwards = PolicyRuleEvaluator.Evaluate(
            new PolicyRuleSet("x", [strict, lenient]), Arguments("{}"), Caller(), DateTimeOffset.UtcNow);

        forwards.Effect.Should().Be(PolicyEffect.Deny);
        backwards.Effect.Should().Be(PolicyEffect.Deny);
    }

    [Fact]
    public void ARuleAboutAnUnknownFieldNeverMatches()
    {
        // The direction of this mistake decides whether a misspelled policy is inert or
        // catastrophic. A typo must not make a rule apply to everything.
        var rules = new PolicyRuleSet("x",
            [new PolicyRule("typo", [new PolicyCondition("argumnet.amount", PolicyOperator.GreaterThan, "0")],
                PolicyEffect.Deny)]);

        PolicyRuleEvaluator.Evaluate(rules, Arguments("""{"amount": 500}"""), Caller(), DateTimeOffset.UtcNow)
            .Effect.Should().Be(PolicyEffect.Allow);
    }

    [Fact]
    public void ARefundOverTheThresholdRequiresTwoApprovers()
    {
        // The brief's own example, as a rule.
        var rules = new PolicyRuleSet("issue_refund",
        [
            new PolicyRule(
                "large refunds need two managers",
                [new PolicyCondition("argument.amount", PolicyOperator.GreaterThan, "5000")],
                PolicyEffect.Escalate,
                ApproverRole: Roles.Admin,
                ApprovalsRequired: 2)
        ]);

        var under = PolicyRuleEvaluator.Evaluate(
            rules, Arguments("""{"amount": 100}"""), Caller(), DateTimeOffset.UtcNow);

        var over = PolicyRuleEvaluator.Evaluate(
            rules, Arguments("""{"amount": 50000}"""), Caller(), DateTimeOffset.UtcNow);

        under.Effect.Should().Be(PolicyEffect.Allow);

        over.Effect.Should().Be(PolicyEffect.Escalate);
        over.ApprovalsRequired.Should().Be(2);
        over.ApproverRole.Should().Be(Roles.Admin);
    }

    [Fact]
    public void InflatingAnArgumentMakesTheRuleMatchHarderNotLess()
    {
        // Arguments come from a model, and a rule reads them - which is worth being explicit about.
        // The rule is not trusting the value, it is constraining it, so a model cannot escape a
        // threshold by exaggerating.
        var rules = new PolicyRuleSet("issue_refund",
        [
            new PolicyRule(
                "large",
                [new PolicyCondition("argument.amount", PolicyOperator.GreaterThan, "5000")],
                PolicyEffect.Deny)
        ]);

        foreach (var amount in new[] { "5001", "999999999" })
        {
            PolicyRuleEvaluator.Evaluate(
                    rules, Arguments($$"""{"amount": {{amount}}}"""), Caller(), DateTimeOffset.UtcNow)
                .Effect.Should().Be(PolicyEffect.Deny);
        }
    }

    [Fact]
    public void ANumberSentAsAStringStillCompares()
    {
        // Models produce both. A rule about an amount should not stop applying because the value
        // arrived quoted - which would be a silent bypass rather than a bug report.
        var rules = new PolicyRuleSet("issue_refund",
        [
            new PolicyRule(
                "large",
                [new PolicyCondition("argument.amount", PolicyOperator.GreaterThan, "5000")],
                PolicyEffect.Deny)
        ]);

        PolicyRuleEvaluator.Evaluate(
                rules, Arguments("""{"amount": "50000"}"""), Caller(), DateTimeOffset.UtcNow)
            .Effect.Should().Be(PolicyEffect.Deny);
    }

    [Fact]
    public void ThereIsNoTimeoutActionThatApproves()
    {
        // A timeout is the absence of a decision. A policy that could turn silence into consent
        // would make an unattended queue into a rubber stamp.
        Enum.GetNames<PolicyTimeoutAction>()
            .Should().NotContain(name => name.Contains("Approve", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EffectStrictnessOrderingIsLoadBearing()
    {
        // The evaluator takes the strictest matching effect, and "strictest" is this enum's order.
        // Reordering the values would silently change what every existing policy set means.
        ((int)PolicyEffect.Allow).Should().BeLessThan((int)PolicyEffect.RequireApproval);
        ((int)PolicyEffect.RequireApproval).Should().BeLessThan((int)PolicyEffect.Escalate);
        ((int)PolicyEffect.Escalate).Should().BeLessThan((int)PolicyEffect.Deny);
    }

    private static PolicyRuleSet RandomRuleSet(Random random)
    {
        var rules = new List<PolicyRule>();

        for (var index = 0; index < random.Next(0, 5); index++)
        {
            var conditions = new List<PolicyCondition>();

            for (var condition = 0; condition < random.Next(0, 3); condition++)
            {
                conditions.Add(new PolicyCondition(
                    Pick(random, "argument.amount", "caller.role", "time.hour", "nonsense.field"),
                    Pick(random, Enum.GetValues<PolicyOperator>()),
                    Pick(random, "100", "5000", Roles.Admin, "12", "anything")));
            }

            rules.Add(new PolicyRule(
                $"rule-{index}",
                conditions,
                Pick(random, Enum.GetValues<PolicyEffect>()),
                ApprovalsRequired: random.Next(1, 4)));
        }

        return new PolicyRuleSet("test", rules);
    }

    private static JsonElement RandomArguments(Random random) =>
        Arguments(Pick(random,
            "{}",
            """{"amount": 1}""",
            """{"amount": 100000}""",
            """{"amount": "7500"}""",
            """{"reason": "customer asked"}"""));

    private static CallerContext RandomCaller(Random random) =>
        Caller(Pick(random, Roles.Viewer, Roles.User, Roles.Analyst, Roles.Admin));

    private static T Pick<T>(Random random, params T[] options) => options[random.Next(options.Length)];

    private static JsonElement Arguments(string json) => JsonDocument.Parse(json).RootElement;

    private static CallerContext Caller(string role = Roles.Analyst) => new()
    {
        TenantId = "acme",
        UserId = "someone@acme.test",
        CorrelationId = "test",
        Roles = new HashSet<string>(StringComparer.Ordinal) { role },
        Permissions = new HashSet<string>(StringComparer.Ordinal) { Permissions.OrderWrite }
    };
}
