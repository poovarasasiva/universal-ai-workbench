using System.Collections.Concurrent;

namespace UniversalAIWorkbench.Application.Configuration;

/// <summary>What a model can do. Null means nobody has said.</summary>
public sealed class ModelCapabilities
{
    /// <summary>
    /// The model id, as the provider reports it.
    ///
    /// A value rather than a dictionary key for the same reason as ModelPrice.Id: a colon is the
    /// configuration path separator and every Ollama tag has one, so a keyed entry for
    /// "qwen2.5:1.5b" is never found at lookup time.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    public bool? ToolCalling { get; set; }

    /// <summary>Whether the provider can constrain decoding to a JSON schema.</summary>
    public bool? StructuredOutput { get; set; }

    public bool? Vision { get; set; }

    /// <summary>
    /// Whether the model honours a reasoning effort setting.
    ///
    /// The one capability here that must be opted into rather than assumed. The others cost a
    /// wasted round trip when guessed wrong; this one takes the request down - Ollama answers a
    /// thinking request to a model that cannot think with an error, not by ignoring it. So null
    /// means "do not send it", and only an explicit true turns the setting on.
    /// </summary>
    public bool? Reasoning { get; set; }

    public bool? Streaming { get; set; }

    /// <summary>Context window in tokens, when known. Reporting only; nothing enforces it yet.</summary>
    public int? ContextTokens { get; set; }
}

/// <summary>
/// What each model can do.
///
/// The platform assumed every model could do everything and found out otherwise by failing. The
/// clearest case: structured output. Ollama compiles a narrower JSON Schema subset than hosted
/// providers, and which constructs it rejects is not discoverable up front - so every structured
/// call made a constrained request, had it refused, and retried unconstrained. Correct, and one
/// wasted model round trip every time, for the entire life of the process.
///
/// Two sources, and the order matters. Configuration is what an operator asserts. Observation is
/// what the provider actually did. Observation wins, because a model that has just refused a
/// schema cannot do structured output whatever the configuration claims - but it is never
/// persisted, so a provider upgrade is picked up on the next restart rather than being remembered
/// as broken for ever.
/// </summary>
public sealed class ModelCapabilityOptions
{
    public const string SectionName = "ModelCapabilities";

    public IList<ModelCapabilities> Models { get; set; } = [];
}

/// <summary>
/// The registry. Singleton: what a provider can do is a property of the deployment, not of a
/// request, and learning it per request would learn it repeatedly.
/// </summary>
public interface IModelCapabilityRegistry
{
    /// <summary>
    /// Whether this model can constrain decoding to a schema.
    ///
    /// Null means unknown, and unknown means "try it". Assuming false would permanently downgrade
    /// every model nobody had configured; assuming true is what the platform did before, and cost
    /// a wasted round trip per call on the models that cannot.
    /// </summary>
    bool? SupportsStructuredOutput(string modelId);

    /// <summary>Records what a provider actually did. Overrides configuration for this process.</summary>
    void ObserveStructuredOutput(string modelId, bool supported);

    /// <summary>Everything known about a model, configuration merged with observation.</summary>
    ModelCapabilities Describe(string modelId);
}

public sealed class ModelCapabilityRegistry : IModelCapabilityRegistry
{
    private readonly ConcurrentDictionary<string, bool> _observedStructuredOutput =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Microsoft.Extensions.Options.IOptionsMonitor<ModelCapabilityOptions> _options;

    public ModelCapabilityRegistry(
        Microsoft.Extensions.Options.IOptionsMonitor<ModelCapabilityOptions> options) =>
        _options = options;

    public bool? SupportsStructuredOutput(string modelId)
    {
        // Observation first: a model that has just refused a schema cannot do it, whatever an
        // operator wrote in configuration.
        if (_observedStructuredOutput.TryGetValue(modelId, out var observed))
        {
            return observed;
        }

        return Configured(modelId)?.StructuredOutput;
    }

    public void ObserveStructuredOutput(string modelId, bool supported) =>
        _observedStructuredOutput[modelId] = supported;

    public ModelCapabilities Describe(string modelId)
    {
        var configured = Configured(modelId);

        return new ModelCapabilities
        {
            ToolCalling = configured?.ToolCalling,
            StructuredOutput = SupportsStructuredOutput(modelId),
            Vision = configured?.Vision,
            Streaming = configured?.Streaming,
            Reasoning = configured?.Reasoning,
            ContextTokens = configured?.ContextTokens
        };
    }

    private ModelCapabilities? Configured(string modelId) =>
        _options.CurrentValue.Models.FirstOrDefault(
            entry => string.Equals(entry.Id, modelId, StringComparison.OrdinalIgnoreCase));
}
