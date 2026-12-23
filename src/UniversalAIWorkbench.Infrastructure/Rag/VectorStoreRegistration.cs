using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Rag;

namespace UniversalAIWorkbench.Infrastructure.Rag;

/// <summary>
/// The one place a vector store is chosen. A new store is: an <see cref="IVectorStore"/>
/// implementation, a <see cref="VectorStoreProvider"/> value, a branch here, and a health check
/// in the API's HealthSetup.
/// </summary>
internal static class VectorStoreRegistration
{
    public static void AddWorkbenchVectorStore(
        this IServiceCollection services, IConfiguration configuration)
    {
        // ---- RAG ----
        //
        // The vector store is chosen here, once, from configuration. Nothing downstream asks which
        // one it got: the Retriever, the ingestion pipeline and every workflow see IVectorStore
        // and could not tell the difference if they tried.
        var vectorStore = ProviderSetting.Read(
            configuration, $"{RagOptions.SectionName}:VectorStore", VectorStoreProvider.Qdrant);

        if (vectorStore == VectorStoreProvider.AzureAISearch)
        {
            services.AddSingleton<IVectorStore, Rag.AzureAISearchVectorStore>();
        }
        else
        {
            var qdrantUri = new Uri(configuration.GetConnectionString("Qdrant") ?? "http://localhost:6334");
            services.AddSingleton(_ => new Qdrant.Client.QdrantClient(qdrantUri.Host, qdrantUri.Port, https: qdrantUri.Scheme == "https",
                // Only a hosted Qdrant asks for one; the local container has none.
                apiKey: configuration["Rag:QdrantApiKey"] is { Length: > 0 } key ? key : null));
            services.AddSingleton<IVectorStore, Rag.QdrantVectorStore>();
        }
    }
}
