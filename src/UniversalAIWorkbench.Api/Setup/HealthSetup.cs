using Microsoft.Extensions.Diagnostics.HealthChecks;
using UniversalAIWorkbench.Api.HealthChecks;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Setup;

internal static class HealthSetup
{
    /// <summary>Readiness checks, matched to the providers actually configured.</summary>
    public static void AddWorkbenchHealthChecks(this WebApplicationBuilder builder)
    {
        // Readiness verifies only dependencies the application genuinely cannot serve without.
        // Optional integrations must never be able to mark the whole application unhealthy.
        var healthChecks = builder.Services.AddHealthChecks();

        var aiProvider = builder.Configuration.GetValue<AiProvider>($"{AiOptions.SectionName}:Provider");
        if (aiProvider == AiProvider.Ollama)
        {
            healthChecks.AddCheck<OllamaHealthCheck>(
                "ollama", HealthStatus.Unhealthy, tags: ["ready", "ai"]);
        }

        healthChecks.AddDbContextCheck<WorkbenchDbContext>("postgres", tags: ["ready", "data"]);

        // Gated on the feature flag: a deployment with RAG disabled must not be marked unhealthy for a
        // dependency it never calls.
        if (builder.Configuration.GetValue<bool>($"{FeatureOptions.SectionName}:Rag"))
        {
            // Matched to the configured vector store, not registered unconditionally.
            //
            // The Qdrant check takes a QdrantClient, which is not registered when Azure AI Search is
            // selected - so leaving it in place turned /health into an unresolvable-service exception
            // rather than a health report. A health endpoint that throws is worse than one that reports
            // unhealthy: it looks like the application is broken in some unrelated way.
            var configuredVectorStore = builder.Configuration.GetValue(
                $"{RagOptions.SectionName}:VectorStore", VectorStoreProvider.Qdrant);

            if (configuredVectorStore == VectorStoreProvider.AzureAISearch)
            {
                healthChecks.AddCheck<AzureAISearchHealthCheck>(
                    "azure-ai-search", HealthStatus.Unhealthy, tags: ["ready", "rag"]);
            }
            else
            {
                healthChecks.AddCheck<QdrantHealthCheck>("qdrant", HealthStatus.Unhealthy, tags: ["ready", "rag"]);
            }
        }
    }
}
