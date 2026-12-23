using Microsoft.Extensions.AI;
using OllamaSharp;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>Models served by Ollama, local or remote (AI:Ollama:Endpoint).</summary>
internal sealed class OllamaLlmProvider(IHttpClientFactory httpClients) : ILlmProvider
{
    public AiProvider Provider => AiProvider.Ollama;

    public IChatClient CreateChatClient(AiOptions options, string modelId) => Client(options, modelId);

    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiOptions options) =>
        Client(options, options.Models.Embedding);

    /// <summary>A pooled HttpClient, so sockets are reused across every AI call.</summary>
    private OllamaApiClient Client(AiOptions options, string modelId)
    {
        var client = httpClients.CreateClient(AiHttpClients.Provider);
        client.BaseAddress = options.Ollama.Endpoint;
        return new OllamaApiClient(client, modelId);
    }
}
