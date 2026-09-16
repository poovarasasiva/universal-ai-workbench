using FluentAssertions;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Configuration;

/// <summary>
/// What a model can do.
///
/// The platform used to assume every model could do everything and find out otherwise by failing -
/// a constrained request, a refusal, and an unconstrained retry, on every structured call for the
/// life of the process. These pin down the three states that matter and which source wins.
/// </summary>
public class ModelCapabilityRegistryTests
{
    [Fact]
    public void UnknownMeansUnknown_NotUnsupported()
    {
        // Null rather than false. Assuming false would permanently downgrade every model nobody
        // had configured, which is a worse failure than the wasted round trip this exists to avoid:
        // a capable model would silently stop using constrained decoding.
        Create().SupportsStructuredOutput("a-model-nobody-configured").Should().BeNull();
    }

    [Fact]
    public void ConfigurationIsUsedWhenThereIsNoObservation()
    {
        var registry = Create(("gpt-x", new ModelCapabilities { StructuredOutput = true }));

        registry.SupportsStructuredOutput("gpt-x").Should().BeTrue();
    }

    [Fact]
    public void ObservationBeatsConfiguration()
    {
        // The decisive rule. A model that has just refused a schema cannot do structured output,
        // whatever an operator wrote in a settings file - and believing the settings file would
        // mean repeating the failed call for ever.
        var registry = Create(("gpt-x", new ModelCapabilities { StructuredOutput = true }));

        registry.ObserveStructuredOutput("gpt-x", supported: false);

        registry.SupportsStructuredOutput("gpt-x").Should().BeFalse();
    }

    [Fact]
    public void ObservationCanAlsoCorrectAPessimisticConfiguration()
    {
        // The other direction matters too: an operator who wrongly marked a capable model as
        // incapable is corrected by what actually happened, rather than being stuck with a
        // downgrade nobody can see.
        var registry = Create(("gpt-x", new ModelCapabilities { StructuredOutput = false }));

        registry.ObserveStructuredOutput("gpt-x", supported: true);

        registry.SupportsStructuredOutput("gpt-x").Should().BeTrue();
    }

    [Fact]
    public void ModelIdsMatchCaseInsensitively()
    {
        // Provider SDKs are inconsistent about casing, and a capability that silently fails to
        // match reads exactly like a model nobody configured.
        var registry = Create(("GPT-X", new ModelCapabilities { StructuredOutput = true }));

        registry.SupportsStructuredOutput("gpt-x").Should().BeTrue();
    }

    [Fact]
    public void ObservationIsPerModel_NotGlobal()
    {
        // One model refusing a schema says nothing about another. A deployment routes several
        // models, and downgrading all of them because the fast one is limited would be a real
        // regression in answer quality.
        var registry = Create();

        registry.ObserveStructuredOutput("small-model", supported: false);

        registry.SupportsStructuredOutput("small-model").Should().BeFalse();
        registry.SupportsStructuredOutput("large-model").Should().BeNull();
    }

    [Fact]
    public void DescribeMergesConfigurationWithObservation()
    {
        var registry = Create(("gpt-x", new ModelCapabilities
        {
            ToolCalling = true,
            StructuredOutput = true,
            Vision = false,
            ContextTokens = 128_000
        }));

        registry.ObserveStructuredOutput("gpt-x", supported: false);

        var described = registry.Describe("gpt-x");

        described.ToolCalling.Should().BeTrue();
        described.ContextTokens.Should().Be(128_000);
        described.Vision.Should().BeFalse();

        // The observed value, not the configured one.
        described.StructuredOutput.Should().BeFalse();
    }

    private static ModelCapabilityRegistry Create(params (string Model, ModelCapabilities Caps)[] configured)
    {
        var options = new ModelCapabilityOptions();

        foreach (var (model, caps) in configured)
        {
            caps.Id = model;
            options.Models.Add(caps);
        }

        return new ModelCapabilityRegistry(new StaticOptionsMonitor<ModelCapabilityOptions>(options));
    }
}
