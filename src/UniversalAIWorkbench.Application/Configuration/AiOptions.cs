using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Configuration;

/// <summary>
/// Which concrete AI provider the composition root binds <c>IChatClient</c> to.
/// Application code never branches on this; only the AI composition root reads it.
/// </summary>
public enum AiProvider
{
    Ollama = 0,
    AzureOpenAI = 1,
    OpenAI = 2
}

/// <summary>Provider-agnostic AI settings. Bound from the "AI" configuration section.</summary>
public sealed class AiOptions
{
    public const string SectionName = "AI";

    public AiProvider Provider { get; set; } = AiProvider.Ollama;

    /// <summary>Logical model roles -> concrete model ids. Enables model routing without hard-coded names.</summary>
    public ModelRoutingOptions Models { get; set; } = new();

    [Range(0.0, 2.0)]
    public double Temperature { get; set; } = 0.2;

    [Range(1, 200_000)]
    public int MaxOutputTokens { get; set; } = 2048;

    [Range(1, 600)]
    public int TimeoutSeconds { get; set; } = 120;

    [Range(0, 10)]
    public int MaxRetries { get; set; } = 3;

    public OllamaOptions Ollama { get; set; } = new();
    public AzureOpenAIOptions AzureOpenAI { get; set; } = new();
    public OpenAIOptions OpenAI { get; set; } = new();
}

/// <summary>
/// Maps task-shaped model roles to provider model ids so callers ask for a role, not a model.
/// </summary>
public sealed class ModelRoutingOptions
{
    /// <summary>Default general-purpose chat model.</summary>
    [Required] public string Chat { get; set; } = "llama3.2";

    /// <summary>Cheap/fast model for classification, routing and summarization.</summary>
    public string? Fast { get; set; }

    /// <summary>Stronger reasoning model for analysis and deep research.</summary>
    public string? Reasoning { get; set; }

    /// <summary>Vision-capable model; null means multimodal is unavailable on this profile.</summary>
    public string? Vision { get; set; }

    [Required] public string Embedding { get; set; } = "nomic-embed-text";

    /// <summary>
    /// Embedding vector dimensions. Never assumed - it must match the configured embedding model,
    /// and changing it requires re-indexing (see EmbeddingVersion).
    /// </summary>
    [Range(8, 8192)]
    public int EmbeddingDimensions { get; set; } = 768;

    /// <summary>
    /// Stamped onto every stored vector. Bump when the embedding model or dimensions change so
    /// incompatible vectors are never mixed at query time.
    /// </summary>
    [Required] public string EmbeddingVersion { get; set; } = "v1";

    public string Resolve(ModelRole role) => role switch
    {
        ModelRole.Fast => Fast ?? Chat,
        ModelRole.Reasoning => Reasoning ?? Chat,
        ModelRole.Vision => Vision ?? throw new NotSupportedException(
            "No vision model is configured for the active AI provider profile."),
        _ => Chat
    };
}

public enum ModelRole
{
    Chat = 0,
    Fast = 1,
    Reasoning = 2,
    Vision = 3
}

public sealed class OllamaOptions
{
    public Uri Endpoint { get; set; } = new("http://localhost:11434");
}

public sealed class AzureOpenAIOptions
{
    public string? Endpoint { get; set; }

    /// <summary>Never committed. Leave empty to use Entra ID / managed identity.</summary>
    public string? ApiKey { get; set; }

    public bool UseManagedIdentity { get; set; } = true;
}

public sealed class OpenAIOptions
{
    public string? ApiKey { get; set; }
    public Uri? Endpoint { get; set; }
}
