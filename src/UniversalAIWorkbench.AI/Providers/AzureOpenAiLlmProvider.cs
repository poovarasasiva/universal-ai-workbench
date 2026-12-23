using Azure.AI.OpenAI;
using Microsoft.Extensions.AI;
using System.ClientModel;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>Azure OpenAI, by managed identity or API key.</summary>
internal sealed class AzureOpenAiLlmProvider : ILlmProvider
{
    public AiProvider Provider => AiProvider.AzureOpenAI;

    public IChatClient CreateChatClient(AiOptions options, string modelId) =>
        Client(options.AzureOpenAI).GetChatClient(modelId).AsIChatClient();

    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(AiOptions options) =>
        Client(options.AzureOpenAI).GetEmbeddingClient(options.Models.Embedding).AsIEmbeddingGenerator();

    private static AzureOpenAIClient Client(AzureOpenAIOptions azure)
    {
        if (string.IsNullOrWhiteSpace(azure.Endpoint))
        {
            throw new InvalidOperationException("AI:AzureOpenAI:Endpoint must be configured.");
        }

        var endpoint = new Uri(azure.Endpoint);

        // Prefer managed identity so no secret exists to leak; API key remains available for
        // local experimentation against a cloud endpoint.
        return azure.UseManagedIdentity || string.IsNullOrWhiteSpace(azure.ApiKey)
            ? new AzureOpenAIClient(endpoint, new Azure.Identity.DefaultAzureCredential())
            : new AzureOpenAIClient(endpoint, new ApiKeyCredential(azure.ApiKey));
    }
}
