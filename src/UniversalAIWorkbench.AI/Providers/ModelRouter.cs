using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Quotas;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>
/// Resolves a fully-configured <see cref="IChatClient"/> for a logical model role.
/// Clients are built once per role and cached for the lifetime of the process: provider SDK
/// clients are thread-safe and expensive to construct, so re-creating them per request would
/// discard connection pooling for no benefit.
/// </summary>
public interface IModelRouter
{
    /// <summary>Gets the cached client for a role, falling back to the chat model when unconfigured.</summary>
    IChatClient GetClient(ModelRole role = ModelRole.Chat);

    /// <summary>Concrete model id currently backing a role - for telemetry and cost attribution.</summary>
    string ResolveModelId(ModelRole role = ModelRole.Chat);

    /// <summary>Whether the active profile can serve this role at all (capability detection).</summary>
    bool Supports(ModelRole role);

    /// <summary>
    /// The client for a specific model, for callers that have already chosen one.
    ///
    /// Exists for <see cref="IModelSelectionPolicy"/>: the policy decides which model a call needs
    /// and the caller then has to be able to ask for it. Same cache, same pipeline, same fallback
    /// composition as asking by role - the only difference is who picked the model.
    /// </summary>
    IChatClient GetClientForModel(string modelId);
}

internal sealed class ModelRouter : IModelRouter, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, IChatClient> _clients = new(StringComparer.Ordinal);

    // Composed clients are cached separately from raw ones. Building the composition inside the
    // raw cache's factory would re-enter the same ConcurrentDictionary for the fallback model,
    // which is the documented way to deadlock GetOrAdd.
    private readonly ConcurrentDictionary<string, IChatClient> _composed = new(StringComparer.Ordinal);

    private readonly AiOptions _options;
    private readonly IOptionsMonitor<FallbackOptions> _fallback;
    private readonly ITenantAiOverrides _tenants;
    private readonly IServiceProvider _services;
    private readonly ILogger<ModelRouter> _logger;

    public ModelRouter(
        IOptions<AiOptions> options,
        IOptionsMonitor<FallbackOptions> fallback,
        ITenantAiOverrides tenants,
        IServiceProvider services,
        ILogger<ModelRouter> logger)
    {
        _options = options.Value;
        _fallback = fallback;
        _tenants = tenants;
        _services = services;
        _logger = logger;
    }

    public bool Supports(ModelRole role) => role switch
    {
        ModelRole.Vision => !string.IsNullOrWhiteSpace(_options.Models.Vision),
        _ => true
    };

    /// <summary>
    /// The model backing a role for the tenant this call belongs to.
    ///
    /// Read from the ambient tenant rather than passed in, for the same reason the token ledger
    /// and the run provenance are: this router is a singleton reached from a cached pipeline, and
    /// threading a tenant through every call site that resolves a model would put a tenant
    /// parameter on code that has no other reason to know about tenancy.
    ///
    /// The client cache is keyed by model id, so a second tenant on a second model simply gets a
    /// second entry. Nothing about one tenant's client is shared with another's beyond the
    /// provider connection, which is the deployment's own.
    /// </summary>
    public string ResolveModelId(ModelRole role) =>
        _tenants.Resolve(AmbientTenant.Current, role) ?? _options.Models.Resolve(role);

    public IChatClient GetClient(ModelRole role = ModelRole.Chat) =>
        GetClientForModel(ResolveModelId(role));

    public IChatClient GetClientForModel(string modelId)
    {
        return ResolveFallbackModelId(modelId) is { } fallbackModelId
            ? _composed.GetOrAdd(
                $"{modelId}|{fallbackModelId}",
                key => new FallbackChatClient(
                    Raw(modelId),
                    Raw(fallbackModelId),
                    modelId,
                    fallbackModelId,
                    _logger,
                    _fallback.CurrentValue.AllowForHighRisk))
            : Raw(modelId);
    }

    /// <summary>
    /// The fallback model for a primary, or null when this call should not have one.
    ///
    /// Returns null when fallback is disabled, unconfigured, names a role that does not exist, or
    /// resolves to the model we are already using - falling back to the model that just failed
    /// would only double the latency of the failure.
    /// </summary>
    private string? ResolveFallbackModelId(string primaryModelId)
    {
        var options = _fallback.CurrentValue;

        if (!options.Enabled || string.IsNullOrWhiteSpace(options.FallbackRole))
        {
            return null;
        }

        if (!Enum.TryParse<ModelRole>(options.FallbackRole, ignoreCase: true, out var fallbackRole))
        {
            _logger.LogWarning(
                "Fallback:FallbackRole '{Role}' is not a known model role; fallback is inactive.",
                options.FallbackRole);

            return null;
        }

        var fallbackModelId = ResolveModelId(fallbackRole);

        return string.Equals(fallbackModelId, primaryModelId, StringComparison.Ordinal)
            ? null
            : fallbackModelId;
    }

    private IChatClient Raw(string modelId) => _clients.GetOrAdd(modelId, static (id, state) =>
    {
        state._logger.LogInformation(
            "Creating chat client for provider {Provider} model {ModelId}", state._options.Provider, id);

        var inner = LlmProviders.For(state._services, state._options.Provider)
            .CreateChatClient(state._options, id);
        return AiPipeline.Build(inner, state._services);
    }, this);

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients.Values)
        {
            switch (client)
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }

        // Composed wrappers delegate to the clients just disposed, so they are dropped rather than
        // disposed again.
        _composed.Clear();
        _clients.Clear();
    }
}
