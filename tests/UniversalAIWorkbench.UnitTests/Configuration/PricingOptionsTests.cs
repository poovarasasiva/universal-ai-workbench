using FluentAssertions;
using UniversalAIWorkbench.Application.Configuration;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Configuration;

/// <summary>
/// What a call costs.
///
/// The decisive case is the one where nobody has priced the model. "Free" and "unknown" are
/// different facts, and a cost figure that is wrong must not be wrong downwards.
/// </summary>
public class PricingOptionsTests
{
    [Fact]
    public void ReturnsNullForAnUnpricedModel()
    {
        // Not zero. A missing configuration entry must never be reported as a call that cost
        // nothing, because that understates a bill silently and in the one dangerous direction.
        var pricing = new PricingOptions();

        pricing.CostOf("some-model-nobody-priced", 1_000_000, 1_000_000).Should().BeNull();
    }

    [Fact]
    public void ReturnsZeroForAModelPricedAtZero()
    {
        // A local model really does cost nothing, and that is a different answer from "unknown".
        var pricing = Priced("llama3.2", input: 0, output: 0);

        pricing.CostOf("llama3.2", 1_000_000, 1_000_000).Should().Be(0m);
    }

    [Fact]
    public void PricesInputAndOutputSeparately()
    {
        // They cost different amounts on every metered provider, so one blended rate would be
        // wrong for every call that is not an exactly average mix.
        var pricing = Priced("gpt-x", input: 2.50m, output: 10.00m);

        var cost = pricing.CostOf("gpt-x", inputTokens: 1_000_000, outputTokens: 500_000);

        cost.Should().Be(2.50m + 5.00m);
    }

    [Fact]
    public void ScalesBelowAMillionTokens()
    {
        // The common case by far: a chat turn is hundreds of tokens, not millions.
        var pricing = Priced("gpt-x", input: 3.00m, output: 15.00m);

        var cost = pricing.CostOf("gpt-x", inputTokens: 1_000, outputTokens: 200);

        cost.Should().Be(0.003m + 0.003m);
    }

    [Fact]
    public void MatchesModelIdsCaseInsensitively()
    {
        // Provider ids are inconsistently cased across SDKs, and a price that silently fails to
        // match reads exactly like a model nobody priced.
        var pricing = Priced("GPT-X", input: 1m, output: 1m);

        pricing.CostOf("gpt-x", 1_000_000, 0).Should().Be(1m);
    }

    [Fact]
    public void CostsNothingForZeroTokens()
    {
        var pricing = Priced("gpt-x", input: 5m, output: 5m);

        pricing.CostOf("gpt-x", 0, 0).Should().Be(0m);
    }

    private static PricingOptions Priced(string model, decimal input, decimal output) => new()
    {
        Models = new Dictionary<string, ModelPrice>(StringComparer.OrdinalIgnoreCase)
        {
            [model] = new() { InputPerMillion = input, OutputPerMillion = output }
        }
    };
}
