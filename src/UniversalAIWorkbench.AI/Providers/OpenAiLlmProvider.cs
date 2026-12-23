using Microsoft.Extensions.AI;
using OpenAI;
using System.ClientModel;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>OpenAI, or any service speaking its API (set AI:OpenAI:Endpoint).</summary>
internal sealed class OpenAiLlmProvider : ILlmProvider
{
    public AiProvider Provider => AiProvider.OpenAI;

    public IChatClient CreateChatClient(AiOptions options, string modelId) =>
        Client(options.OpenAI).GetChatClient(modelId).AsIChatClient();

    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiOptions options) =>
        Client(options.OpenAI).GetEmbeddingClient(options.Models.Embedding).AsIEmbeddingGenerator();

    private static OpenAIClient Client(OpenAIOptions openAi)
    {
        if (string.IsNullOrWhiteSpace(openAi.ApiKey))
        {
            throw new InvalidOperationException("AI:OpenAI:ApiKey must be configured.");
        }

        var credential = new ApiKeyCredential(openAi.ApiKey);
        return openAi.Endpoint is null
            ? new OpenAIClient(credential)
            : new OpenAIClient(credential, new OpenAIClientOptions { Endpoint = openAi.Endpoint });
    }
}
