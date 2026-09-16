using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.UnitTests.Chat;

namespace UniversalAIWorkbench.UnitTests.Fakes;

/// <summary>
/// The real selection policy, configured the way a fresh deployment is.
///
/// A fake would let the chat tests pass while the wiring between them was broken. Using the real
/// policy with empty configuration also pins the property that matters most for existing
/// deployments: with nothing configured, selection resolves the same single model the router
/// always did, so adding the policy changed no behaviour.
/// </summary>
internal static class TestModelSelection
{
    public static IModelSelectionPolicy Default(AiOptions? ai = null) =>
        new ModelSelectionPolicy(
            new StaticOptionsMonitor<ModelSelectionOptions>(new ModelSelectionOptions()),
            new StaticOptionsMonitor<AiOptions>(ai ?? new AiOptions()),
            new NoTenantOverrides(),
            new ModelCapabilityRegistry(
                new StaticOptionsMonitor<ModelCapabilityOptions>(new ModelCapabilityOptions())),
            NullLogger<ModelSelectionPolicy>.Instance);
}

/// <summary>The real reasoning policy with nothing configured: it sends no option at all.</summary>
internal static class TestReasoning
{
    public static UniversalAIWorkbench.AI.Providers.ModelReasoningPolicy Default() =>
        new(new StaticOptionsMonitor<ModelReasoningOptions>(new ModelReasoningOptions()),
            new ModelCapabilityRegistry(
                new StaticOptionsMonitor<ModelCapabilityOptions>(new ModelCapabilityOptions())),
            NullLogger<UniversalAIWorkbench.AI.Providers.ModelReasoningPolicy>.Instance);
}

internal sealed class NoTenantOverrides : ITenantAiOverrides
{
    public string? Resolve(string? tenantId, ModelRole role) => null;
}
