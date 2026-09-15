using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Capabilities;

/// <summary>
/// Capability policy: an administrator's stored decisions, enforced on every call.
///
/// This is a live security control edited from a screen, so the property that matters most is not
/// that it blocks things - it is that it can ONLY block things. An administration UI that could
/// grant access would make admin.manage a master key to every other permission in the system, and
/// the role-to-permission mapping underneath would be decoration.
/// </summary>
public class CapabilityPolicyEvaluatorTests
{
    /// <summary>A call with no arguments. These tests are about the switch and the role list,
    /// which decide from the caller alone - the rules that read arguments have their own suite.</summary>
    private static readonly System.Text.Json.JsonElement NoArguments =
        System.Text.Json.JsonDocument.Parse("{}").RootElement;

    private static CapabilityDescriptor Descriptor(string name = "get_order_status") => new()
    {
        Name = name,
        Description = "Test capability.",
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.OrderRead,
        InputSchema = JsonSerializer.Deserialize<JsonElement>("""{"type":"object"}"""),
    };

    private static CallerContext Caller(params string[] roles) => new()
    {
        TenantId = "acme",
        UserId = "alice",
        CorrelationId = "test",
        Roles = new HashSet<string>(roles),
        Permissions = new HashSet<string> { Permissions.OrderRead },
    };

    private static CapabilityPolicyEvaluator Evaluator(params CapabilityPolicy[] policies) =>
        new(new FakeStore(policies), NullLogger<CapabilityPolicyEvaluator>.Instance);

    [Fact]
    public async Task AllowsACapabilityNobodyHasConfigured()
    {
        // Unconfigured means unrestricted. The alternative - deny until explicitly enabled - means
        // every newly added capability is invisible until somebody remembers it exists.
        var decision = await Evaluator().EvaluateAsync(Descriptor(), Caller("Analyst"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task RefusesACapabilityAnAdministratorTurnedOff()
    {
        var evaluator = Evaluator(new CapabilityPolicy("get_order_status", Enabled: false, []));

        var decision = await evaluator.EvaluateAsync(Descriptor(), Caller("Admin"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeFalse();
        decision.Error!.Code.Should().Be("capability.disabled_by_policy");
    }

    [Fact]
    public async Task RefusesEvenAnAdministratorWhenTheCapabilityIsOff()
    {
        // Off means off. A switch that the person who flipped it can still walk through is not a
        // control, and "it still worked for me" is how a disabled capability goes unnoticed.
        var evaluator = Evaluator(new CapabilityPolicy("get_order_status", Enabled: false, []));

        var decision = await evaluator.EvaluateAsync(Descriptor(), Caller("Admin"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task AllowsACallerHoldingOneOfTheAllowedRoles()
    {
        var evaluator = Evaluator(
            new CapabilityPolicy("get_order_status", Enabled: true, ["Analyst", "Admin"]));

        var decision = await evaluator.EvaluateAsync(Descriptor(), Caller("Analyst"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task RefusesACallerHoldingNoneOfTheAllowedRoles()
    {
        var evaluator = Evaluator(
            new CapabilityPolicy("get_order_status", Enabled: true, ["Admin"]));

        var decision = await evaluator.EvaluateAsync(Descriptor(), Caller("Support"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeFalse();
        decision.Error!.Code.Should().Be("capability.role_not_permitted");
    }

    [Fact]
    public async Task MatchesRoleNamesWithoutRegardToCase()
    {
        // Role names arrive from a token and from a settings screen, and the two have no reason to
        // agree on capitalisation.
        var evaluator = Evaluator(
            new CapabilityPolicy("get_order_status", Enabled: true, ["analyst"]));

        var decision = await evaluator.EvaluateAsync(Descriptor(), Caller("Analyst"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task TreatsAnEmptyRoleListAsNoRestriction()
    {
        var evaluator = Evaluator(new CapabilityPolicy("get_order_status", Enabled: true, []));

        var decision = await evaluator.EvaluateAsync(Descriptor(), Caller("Viewer"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task LeavesOtherCapabilitiesAlone()
    {
        // Policy is per capability. Disabling one must not quietly restrict its neighbours.
        var evaluator = Evaluator(new CapabilityPolicy("cancel_order", Enabled: false, []));

        var decision = await evaluator
            .EvaluateAsync(Descriptor("get_order_status"), Caller("Analyst"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task RefusesWhenThePolicyStoreCannotBeRead()
    {
        // The uncomfortable choice, and the right one. If the store failing meant "allow", then an
        // administrator turns a capability off, the database hiccups, and the thing they disabled
        // starts running again. A capability briefly unavailable is an outage; one briefly
        // un-disabled is a breach of an explicit instruction.
        var evaluator = new CapabilityPolicyEvaluator(
            new ThrowingStore(), NullLogger<CapabilityPolicyEvaluator>.Instance);

        var decision = await evaluator.EvaluateAsync(Descriptor(), Caller("Admin"), NoArguments, CancellationToken.None);

        decision.IsSuccess.Should().BeFalse();
        decision.Error!.Code.Should().Be("capability.policy_unavailable");
    }

    [Fact]
    public async Task ReadsPolicyForTheCallersOwnTenant()
    {
        // Policy is per tenant: one tenant turning a capability off must not turn it off for
        // everyone on the deployment.
        var store = new FakeStore([new CapabilityPolicy("get_order_status", Enabled: false, [])]);
        var evaluator = new CapabilityPolicyEvaluator(store, NullLogger<CapabilityPolicyEvaluator>.Instance);

        await evaluator.EvaluateAsync(Descriptor(), Caller("Admin"), NoArguments, CancellationToken.None);

        store.AskedFor.Should().ContainSingle().Which.Should().Be("acme");
    }

    private sealed class FakeStore : ICapabilityPolicyStore
    {
        private readonly Dictionary<string, CapabilityPolicy> _policies;

        public FakeStore(IEnumerable<CapabilityPolicy> policies) =>
            _policies = policies.ToDictionary(policy => policy.CapabilityName, StringComparer.Ordinal);

        public List<string> AskedFor { get; } = [];

        public Task<IReadOnlyDictionary<string, CapabilityPolicy>> GetAllAsync(
            string tenantId, CancellationToken cancellationToken)
        {
            AskedFor.Add(tenantId);
            return Task.FromResult<IReadOnlyDictionary<string, CapabilityPolicy>>(_policies);
        }

        public Task SaveAsync(
            string tenantId, CapabilityPolicy policy, string updatedBy, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class ThrowingStore : ICapabilityPolicyStore
    {
        public Task<IReadOnlyDictionary<string, CapabilityPolicy>> GetAllAsync(
            string tenantId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the database is unavailable");

        public Task SaveAsync(
            string tenantId, CapabilityPolicy policy, string updatedBy, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the database is unavailable");
    }
}
