using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Quotas;

namespace UniversalAIWorkbench.AI.Middleware;

/// <summary>
/// Records token consumption and cost as OpenTelemetry metrics.
///
/// Token counts are optional: not every local provider reports usage, so absence is recorded as
/// unknown rather than fabricated as zero.
///
/// Every metric is tagged with the tenant as well as the model. Without that, a bill that doubles
/// tells you the platform got busier and nothing about which tenant did it - and "who is spending
/// the money" is the question a cost metric exists to answer.
/// </summary>
public sealed class TokenUsageTracker : IDisposable
{
    public const string MeterName = "UniversalAIWorkbench.AI";

    private readonly Meter _meter;
    private readonly Counter<long> _inputTokens;
    private readonly Counter<long> _outputTokens;
    private readonly Counter<long> _callsWithoutUsage;
    private readonly Counter<double> _cost;
    private readonly Counter<long> _callsWithoutPrice;
    private readonly IOptionsMonitor<PricingOptions> _pricing;

    public TokenUsageTracker(IMeterFactory meterFactory, IOptionsMonitor<PricingOptions> pricing)
    {
        _pricing = pricing;
        _meter = meterFactory.Create(MeterName);
        _inputTokens = _meter.CreateCounter<long>("ai.tokens.input", "token", "Prompt tokens consumed.");
        _outputTokens = _meter.CreateCounter<long>("ai.tokens.output", "token", "Completion tokens produced.");
        _callsWithoutUsage = _meter.CreateCounter<long>(
            "ai.usage.unreported", "call", "AI calls where the provider reported no token usage.");
        _cost = _meter.CreateCounter<double>(
            "ai.cost", "currency", "Estimated spend, for models that have a configured price.");
        _callsWithoutPrice = _meter.CreateCounter<long>(
            "ai.cost.unpriced", "call", "Calls whose model has no configured price, so cost is unknown.");
    }

    public void Record(string modelId, long? inputTokens, long? outputTokens)
    {
        // Attributed to the tenant that caused it. Unattributed calls - a startup task, a test -
        // are tagged as such rather than silently folded into whichever tenant went first.
        var tenant = AmbientTenant.Current ?? "unattributed";

        var tags = new TagList
        {
            { "ai.model", modelId },
            { "tenant", tenant }
        };

        if (inputTokens is null && outputTokens is null)
        {
            _callsWithoutUsage.Add(1, tags);
            return;
        }

        var input = inputTokens ?? 0;
        var output = outputTokens ?? 0;

        if (input > 0)
        {
            _inputTokens.Add(input, tags);
        }

        if (output > 0)
        {
            _outputTokens.Add(output, tags);
        }

        // Null means unpriced, which is reported as its own signal. Recording it as zero would
        // turn a missing configuration entry into an understated bill - the one direction a cost
        // figure must never be wrong in.
        var cost = _pricing.CurrentValue.CostOf(modelId, input, output);

        if (cost is null)
        {
            _callsWithoutPrice.Add(1, tags);
            return;
        }

        if (cost > 0)
        {
            _cost.Add((double)cost.Value, tags);
        }
    }

    public void Dispose() => _meter.Dispose();
}
