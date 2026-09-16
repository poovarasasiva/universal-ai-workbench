using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Configuration;

/// <summary>
/// Choosing the model from what a call needs.
///
/// The guarantee under all of it: a call that will offer tools never gets a model known not to
/// call them. That failure is silent in the worst way - the model does not error, it answers from
/// its own head while the tools sit unused, and the answer reads like every other answer.
/// </summary>
public class ModelSelectionTests
{
    [Fact]
    public void NeverPicksAModelKnownNotToCallTools()
    {
        var policy = Policy(
            candidates: ["chatty", "tooler"],
            capabilities: new()
            {
                ["chatty"] = new ModelCapabilities { ToolCalling = false },
                ["tooler"] = new ModelCapabilities { ToolCalling = true }
            });

        policy.Select(ModelRole.Chat, new ModelRequirements(ToolCalling: true))
            .Value.Should().Be("tooler");
    }

    [Fact]
    public void RefusesRatherThanPickingAnUnsuitableModel()
    {
        // The whole point. Running anyway would produce a confident answer with the tools ignored,
        // and nothing downstream could tell that had happened.
        var policy = Policy(
            candidates: ["chatty"],
            capabilities: new()
            {
                ["chatty"] = new ModelCapabilities { ToolCalling = false }
            });

        var selected = policy.Select(ModelRole.Chat, new ModelRequirements(ToolCalling: true));

        selected.IsSuccess.Should().BeFalse();
        selected.Error!.Code.Should().Be("model.no_suitable_candidate");

        // The message names what was needed, because the fix is a configuration change and the
        // person making it needs to know which capability was missing.
        selected.Error.Message.Should().Contain("tool calling");
    }

    [Fact]
    public void PrefersAKnownCapableModelOverAnUndescribedOne()
    {
        // Unknown is not unsuitable, but it is not evidence either. A model somebody has actually
        // described should win over one nobody has, whatever the order they were listed in.
        var policy = Policy(
            candidates: ["mystery", "tooler"],
            capabilities: new()
            {
                ["tooler"] = new ModelCapabilities { ToolCalling = true }
            });

        policy.Select(ModelRole.Chat, new ModelRequirements(ToolCalling: true))
            .Value.Should().Be("tooler");
    }

    [Fact]
    public void FallsBackToAnUndescribedModelRatherThanRefusing()
    {
        // The capability registry starts empty. Treating silence as "cannot" would refuse every
        // call on a fresh deployment until somebody filled in a table they have never heard of.
        var policy = Policy(candidates: ["mystery"], capabilities: []);

        policy.Select(ModelRole.Chat, new ModelRequirements(ToolCalling: true))
            .Value.Should().Be("mystery");
    }

    [Fact]
    public void RespectsTheOperatorsOrderAmongEquallySuitableModels()
    {
        var policy = Policy(
            candidates: ["first", "second"],
            capabilities: new()
            {
                ["first"] = new ModelCapabilities { ToolCalling = true },
                ["second"] = new ModelCapabilities { ToolCalling = true }
            });

        policy.Select(ModelRole.Chat, new ModelRequirements(ToolCalling: true))
            .Value.Should().Be("first");
    }

    [Fact]
    public void WithNothingConfiguredItResolvesTheModelTheRouterAlwaysDid()
    {
        // Every deployment that predates this policy. Adding it must change nothing for them.
        var policy = Policy(
            candidates: [],
            capabilities: [],
            ai: new AiOptions { Models = new ModelRoutingOptions { Chat = "qwen2.5:1.5b" } });

        policy.Select(ModelRole.Chat, ModelRequirements.None).Value.Should().Be("qwen2.5:1.5b");
    }

    [Fact]
    public void ATenantsOwnModelWinsOverTheDeploymentsCandidates()
    {
        var policy = Policy(
            candidates: ["shared"],
            capabilities: [],
            overrides: new FixedOverride("globex", ModelRole.Chat, "globex-private"));

        policy.Select(ModelRole.Chat, ModelRequirements.None, "globex")
            .Value.Should().Be("globex-private");

        // And another tenant in the same process is unaffected, which is the acceptance criterion.
        policy.Select(ModelRole.Chat, ModelRequirements.None, "acme")
            .Value.Should().Be("shared");
    }

    [Fact]
    public void ATenantsModelIsStillHeldToTheRequirements()
    {
        // An override is a choice of model, not an exemption from what the call needs. A tenant
        // pinned to a model that cannot call tools must fail loudly rather than quietly answer
        // without them.
        var policy = Policy(
            candidates: ["tooler"],
            capabilities: new()
            {
                ["globex-private"] = new ModelCapabilities { ToolCalling = false },
                ["tooler"] = new ModelCapabilities { ToolCalling = true }
            },
            overrides: new FixedOverride("globex", ModelRole.Chat, "globex-private"));

        policy.Select(ModelRole.Chat, new ModelRequirements(ToolCalling: true), "globex")
            .IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void AContextWindowTooSmallDisqualifiesAModel()
    {
        // A model with a smaller window does not fail - it truncates, and the answer looks
        // complete with the middle missing.
        var policy = Policy(
            candidates: ["small", "large"],
            capabilities: new()
            {
                ["small"] = new ModelCapabilities { ContextTokens = 4_096 },
                ["large"] = new ModelCapabilities { ContextTokens = 128_000 }
            });

        policy.Select(ModelRole.Chat, new ModelRequirements(MinimumContextTokens: 32_000))
            .Value.Should().Be("large");
    }

    private static ModelSelectionPolicy Policy(
        IList<string> candidates,
        Dictionary<string, ModelCapabilities> capabilities,
        AiOptions? ai = null,
        ITenantAiOverrides? overrides = null)
    {
        var selection = new ModelSelectionOptions();

        if (candidates.Count > 0)
        {
            selection.Candidates[nameof(ModelRole.Chat)] = candidates;
        }

        var registry = new ModelCapabilityOptions();

        foreach (var (model, described) in capabilities)
        {
            described.Id = model;
            registry.Models.Add(described);
        }

        return new ModelSelectionPolicy(
            new StaticOptionsMonitor<ModelSelectionOptions>(selection),
            new StaticOptionsMonitor<AiOptions>(ai ?? new AiOptions()),
            overrides ?? new Fakes.NoTenantOverrides(),
            new ModelCapabilityRegistry(new StaticOptionsMonitor<ModelCapabilityOptions>(registry)),
            NullLogger<ModelSelectionPolicy>.Instance);
    }

    private sealed class FixedOverride : ITenantAiOverrides
    {
        private readonly string _tenantId;
        private readonly ModelRole _role;
        private readonly string _model;

        public FixedOverride(string tenantId, ModelRole role, string model)
        {
            _tenantId = tenantId;
            _role = role;
            _model = model;
        }

        public string? Resolve(string? tenantId, ModelRole role) =>
            string.Equals(tenantId, _tenantId, StringComparison.OrdinalIgnoreCase) && role == _role
                ? _model
                : null;
    }
}
