using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>
/// One AI vendor: how to build its chat and embedding clients. Everything above this sees only
/// <see cref="IChatClient"/> and <see cref="IEmbeddingGenerator{TInput,TEmbedding}"/>, and the
/// caller wraps both in the shared middleware, so behaviour is the same for every vendor.
///
/// A new vendor is a value in <see cref="AiProvider"/>, a class implementing this, and one
/// registration in AddWorkbenchAi.
/// </summary>
public interface ILlmProvider
{
    /// <summary>The AI:Provider value that selects this implementation.</summary>
    AiProvider Provider { get; }

    IChatClient CreateChatClient(AiOptions options, string modelId);

    IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiOptions options);
}

internal static class LlmProviders
{
    /// <summary>The registered provider for a configured choice. The last registration wins.</summary>
    public static ILlmProvider For(IServiceProvider services, AiProvider provider) =>
        services.GetServices<ILlmProvider>().LastOrDefault(candidate => candidate.Provider == provider)
        ?? throw new InvalidOperationException($"Unsupported AI provider '{provider}'.");
}

public static class AiHttpClients
{
    /// <summary>Named client carrying the shared timeout + resilience handler for AI providers.</summary>
    public const string Provider = "ai-provider";
}
