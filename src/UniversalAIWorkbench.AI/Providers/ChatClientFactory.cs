using Azure.AI.OpenAI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;
using OpenAI;
using System.ClientModel;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>
/// The only place in the solution that knows which concrete AI provider is in use.
/// A factory is justified here because provider selection is genuinely runtime configuration
/// and each provider needs a different client construction path.
/// </summary>
internal static class ChatClientFactory
{
    /// <summary>
    /// Builds the raw provider client for a model id. Caller wraps it with the shared
    /// middleware pipeline, so cross-cutting behaviour is identical across providers.
    /// </summary>
    public static IChatClient CreateInner(AiOptions options, string modelId, IServiceProvider services) =>
        options.Provider switch
        {
            AiProvider.Ollama => CreateOllama(options.Ollama, modelId, services),
            AiProvider.AzureOpenAI => CreateAzureOpenAI(options.AzureOpenAI, modelId),
            AiProvider.OpenAI => CreateOpenAI(options.OpenAI, modelId),
            _ => throw new InvalidOperationException($"Unsupported AI provider '{options.Provider}'.")
        };

    public static IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(
        AiOptions options, IServiceProvider services)
    {
        var modelId = options.Models.Embedding;
        return options.Provider switch
        {
            AiProvider.Ollama => new OllamaApiClient(HttpClientFor(services, options.Ollama.Endpoint), modelId),
            AiProvider.AzureOpenAI => AzureClient(options.AzureOpenAI)
                .GetEmbeddingClient(modelId).AsIEmbeddingGenerator(),
            AiProvider.OpenAI => OpenAIClientFor(options.OpenAI)
                .GetEmbeddingClient(modelId).AsIEmbeddingGenerator(),
            _ => throw new InvalidOperationException($"Unsupported AI provider '{options.Provider}'.")
        };
    }

    private static IChatClient CreateOllama(OllamaOptions ollama, string modelId, IServiceProvider services) =>
        new OllamaApiClient(HttpClientFor(services, ollama.Endpoint), modelId);

    private static IChatClient CreateAzureOpenAI(AzureOpenAIOptions azure, string modelId) =>
        AzureClient(azure).GetChatClient(modelId).AsIChatClient();

    private static IChatClient CreateOpenAI(OpenAIOptions openAi, string modelId) =>
        OpenAIClientFor(openAi).GetChatClient(modelId).AsIChatClient();

    private static AzureOpenAIClient AzureClient(AzureOpenAIOptions azure)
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

    private static OpenAIClient OpenAIClientFor(OpenAIOptions openAi)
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

    /// <summary>
    /// Resolves a pooled HttpClient from IHttpClientFactory so sockets and connections are reused
    /// across every AI call rather than re-created per request.
    /// </summary>
    private static HttpClient HttpClientFor(IServiceProvider services, Uri endpoint)
    {
        var factory = (IHttpClientFactory)services.GetService(typeof(IHttpClientFactory))!;
        var client = factory.CreateClient(AiHttpClients.Provider);
        client.BaseAddress = endpoint;
        return client;
    }
}

public static class AiHttpClients
{
    /// <summary>Named client carrying the shared timeout + resilience handler for AI providers.</summary>
    public const string Provider = "ai-provider";
}
