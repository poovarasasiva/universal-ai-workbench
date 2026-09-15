using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UniversalAIWorkbench.Application.Agents;

/// <summary>One agent as it was at the moment it ran.</summary>
/// <param name="Name">The definition's name.</param>
/// <param name="Version">The version recorded on the definition.</param>
/// <param name="InstructionsHash">
/// SHA-256 of the fully rendered instructions - the exact text the model received, including the
/// untrusted-content rule.
///
/// The hash is the part that earns its place. A version is written by hand and a config edit does
/// not move it, so "agent data v1" says almost nothing on its own; the hash changes whenever the
/// text does, whether or not anyone remembered to bump anything.
/// </param>
public sealed record AgentProvenance(string Name, string Version, string InstructionsHash);

/// <summary>
/// What produced a run's answer.
///
/// Recorded because "why did the agent do that?" is unanswerable six weeks later otherwise. The run
/// history says which workflow ran; this says which agents, on which models, against which index -
/// and, through the instructions hash, whether the prompt was the same one that is in the file now.
///
/// It holds identifiers and hashes, never payloads. Prompts, arguments and results live only in the
/// opt-in, self-expiring trace store; this is safe to keep for the life of the run record.
/// </summary>
public sealed record RunProvenance
{
    [JsonPropertyName("agents")]
    public IReadOnlyList<AgentProvenance> Agents { get; init; } = [];

    /// <summary>Model id per role, e.g. <c>{"Chat": "qwen2.5:1.5b"}</c>.</summary>
    [JsonPropertyName("models")]
    public IReadOnlyDictionary<string, string> Models { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The embedding version in force. Retrieval is only comparable within one version, so an
    /// answer grounded in a superseded index is a different answer even from the same prompt.
    /// </summary>
    [JsonPropertyName("embeddingVersion")]
    public string? EmbeddingVersion { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static RunProvenance? FromJson(string? json) =>
        string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<RunProvenance>(json, SerializerOptions);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

/// <summary>
/// Collects provenance while a run is in progress.
///
/// Scoped, so one instance belongs to one run. It is written from the places that already know the
/// answer - the agent factory knows the definition and the model, the prompt resolver knows the
/// definition - rather than by asking every workflow to remember to report. A workflow that forgot
/// would produce a run whose provenance was quietly incomplete, which is worse than none: an empty
/// field reads as "not recorded", a half-filled one reads as "this is all that ran".
///
/// Deduplicated by name and hash, because an agent used for twelve steps is still one agent.
/// </summary>
public sealed class RunProvenanceCollector
{
    private readonly Dictionary<string, AgentProvenance> _agents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _models = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    private string? _embeddingVersion;

    /// <summary>Records an agent as it was rendered for this run.</summary>
    public void RecordAgent(AgentDefinition definition, string renderedInstructions)
    {
        var entry = new AgentProvenance(
            definition.Name, definition.Version, Hash(renderedInstructions));

        lock (_gate)
        {
            // Keyed by name AND hash: an agent whose instructions were edited mid-run - possible,
            // since definitions are re-read from configuration - genuinely ran twice, as two
            // different things. Collapsing them would hide exactly the edit this exists to catch.
            _agents[$"{entry.Name}@{entry.InstructionsHash}"] = entry;
        }
    }

    public void RecordModel(string role, string modelId)
    {
        lock (_gate)
        {
            _models[role] = modelId;
        }
    }

    public void RecordEmbeddingVersion(string version)
    {
        lock (_gate)
        {
            _embeddingVersion = version;
        }
    }

    /// <summary>
    /// The collected provenance, or null when nothing was recorded.
    ///
    /// Null rather than an empty record, so a run that used no agent at all is stored as "not
    /// recorded" instead of as an assertion that nothing ran.
    /// </summary>
    public RunProvenance? Snapshot()
    {
        lock (_gate)
        {
            if (_agents.Count == 0 && _models.Count == 0 && _embeddingVersion is null)
            {
                return null;
            }

            return new RunProvenance
            {
                Agents = _agents.Values.OrderBy(agent => agent.Name, StringComparer.Ordinal).ToList(),
                Models = new Dictionary<string, string>(_models, StringComparer.Ordinal),
                EmbeddingVersion = _embeddingVersion
            };
        }
    }

    /// <summary>
    /// SHA-256, hex, lowercase.
    ///
    /// Not a security boundary - nobody is attacking their own prompt - but a content identity, and
    /// a cryptographic hash is the cheapest thing that will not collide by accident across the
    /// lifetime of a deployment's run history.
    /// </summary>
    public static string Hash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

/// <summary>
/// The provenance collector for the run the current asynchronous flow belongs to.
///
/// Ambient rather than injected, for the same reason the token ledger is: the agent factory is a
/// singleton - it is cached per model and shared by every caller - so it cannot take a per-run
/// dependency without becoming a captive one. Injecting a scoped collector into a singleton is the
/// classic way to get one run's provenance quietly recorded against every run that follows.
///
/// Null outside a run, and the recorders simply do nothing. A chat request is not a run and has no
/// provenance row to write to.
/// </summary>
public static class AmbientRunProvenance
{
    private static readonly AsyncLocal<RunProvenanceCollector?> Value = new();

    public static RunProvenanceCollector? Current => Value.Value;

    public static IDisposable Use(RunProvenanceCollector collector) => new Scope(collector);

    private sealed class Scope : IDisposable
    {
        private readonly RunProvenanceCollector? _previous;
        private bool _disposed;

        public Scope(RunProvenanceCollector? collector)
        {
            _previous = Value.Value;
            Value.Value = collector;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Value.Value = _previous;
        }
    }
}
