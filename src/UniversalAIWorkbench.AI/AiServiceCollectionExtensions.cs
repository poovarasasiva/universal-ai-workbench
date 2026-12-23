using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.AI.Middleware;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI;

/// <summary>
/// AI composition root. Everything provider-specific is confined to this call graph so that
/// switching providers is a configuration change, not a code change.
/// </summary>
public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddWorkbenchAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AiOptions>()
            .Bind(configuration.GetSection(AiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddMetrics();
        services.AddSingleton<TokenUsageTracker>();

        // Planning. Scoped, because the executor works against one run's workflow context.
        services.AddScoped<Application.Planning.IPlanner, Planning.Planner>();
        services.AddScoped<Planning.PlanExecutor>();

        // Singleton: what a provider can do is a property of the deployment, not of a request, and
        // learning it per request would learn it repeatedly.
        services.AddSingleton<UniversalAIWorkbench.Application.Configuration.IModelCapabilityRegistry,
            UniversalAIWorkbench.Application.Configuration.ModelCapabilityRegistry>();

        var aiOptions = configuration.GetSection(AiOptions.SectionName).Get<AiOptions>() ?? new AiOptions();

        // A single pooled, resilient HttpClient shared by every AI provider call. Retries cover
        // only transient transport failures; the model call itself is not retried blindly.
        services.AddHttpClient(AiHttpClients.Provider)
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(aiOptions.TimeoutSeconds))
            .AddStandardResilienceHandler(resilience =>
            {
                resilience.Retry.MaxRetryAttempts = aiOptions.MaxRetries;
                resilience.Retry.UseJitter = true;
                resilience.AttemptTimeout.Timeout = TimeSpan.FromSeconds(aiOptions.TimeoutSeconds);
                resilience.TotalRequestTimeout.Timeout =
                    TimeSpan.FromSeconds(aiOptions.TimeoutSeconds * (aiOptions.MaxRetries + 1));
                resilience.CircuitBreaker.SamplingDuration =
                    TimeSpan.FromSeconds(Math.Max(aiOptions.TimeoutSeconds * 2, 30));
            });

        // One registration per AI vendor. AI:Provider picks which is used.
        services.AddSingleton<ILlmProvider, OllamaLlmProvider>();
        services.AddSingleton<ILlmProvider, AzureOpenAiLlmProvider>();
        services.AddSingleton<ILlmProvider, OpenAiLlmProvider>();

        services.AddSingleton<IModelRouter, ModelRouter>();

        // Application code injects IChatClient directly for the common case and only reaches for
        // IModelRouter when it genuinely needs a non-default model role.
        services.AddSingleton<IChatClient>(sp => sp.GetRequiredService<IModelRouter>().GetClient());

        // Singleton because it holds the "already warned" set: the whole point is that an
        // unsupported effort is reported once rather than on every call.
        services.AddSingleton<ModelReasoningPolicy>();

        // Registered here rather than with the other capabilities: it needs AgentRuntime, which
        // lives in this project, and Infrastructure does not reference it. Bounded per agent by
        // that agent's own SubAgents allow-list - one that lists none is told so by name.
        services.AddScoped<Application.Capabilities.ICapability, Agents.DelegationCapability>();

        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            var generator = LlmProviders.For(sp, options.Provider).CreateEmbeddingGenerator(options);

            // Wrapped rather than called explicitly, so every caller benefits without knowing -
            // ingestion, retrieval and anything added later. The cache is a property of embedding,
            // not a thing each call site has to remember.
            return new CachingEmbeddingGenerator(
                generator,
                sp.GetRequiredService<Microsoft.Extensions.Caching.Distributed.IDistributedCache>(),
                sp.GetRequiredService<IOptionsMonitor<AiOptions>>(),
                sp.GetRequiredService<ILogger<CachingEmbeddingGenerator>>());
        });

        return services;
    }
}
