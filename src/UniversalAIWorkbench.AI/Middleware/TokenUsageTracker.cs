using System.Diagnostics.Metrics;

namespace UniversalAIWorkbench.AI.Middleware;

/// <summary>
/// Records token consumption as OpenTelemetry metrics. Token counts are optional: not every
/// local provider reports usage, so absence is recorded as unknown rather than fabricated.
/// </summary>
public sealed class TokenUsageTracker : IDisposable
{
    public const string MeterName = "UniversalAIWorkbench.AI";

    private readonly Meter _meter;
    private readonly Counter<long> _inputTokens;
    private readonly Counter<long> _outputTokens;
    private readonly Counter<long> _callsWithoutUsage;

    public TokenUsageTracker(IMeterFactory meterFactory)
    {
        _meter = meterFactory.Create(MeterName);
        _inputTokens = _meter.CreateCounter<long>("ai.tokens.input", "token", "Prompt tokens consumed.");
        _outputTokens = _meter.CreateCounter<long>("ai.tokens.output", "token", "Completion tokens produced.");
        _callsWithoutUsage = _meter.CreateCounter<long>(
            "ai.usage.unreported", "call", "AI calls where the provider reported no token usage.");
    }

    public void Record(string modelId, long? inputTokens, long? outputTokens)
    {
        var tag = new KeyValuePair<string, object?>("ai.model", modelId);

        if (inputTokens is null && outputTokens is null)
        {
            _callsWithoutUsage.Add(1, tag);
            return;
        }

        if (inputTokens is > 0)
        {
            _inputTokens.Add(inputTokens.Value, tag);
        }

        if (outputTokens is > 0)
        {
            _outputTokens.Add(outputTokens.Value, tag);
        }
    }

    public void Dispose() => _meter.Dispose();
}
