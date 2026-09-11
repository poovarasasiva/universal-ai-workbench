using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;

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
}

internal sealed class ModelRouter : IModelRouter, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, IChatClient> _clients = new(StringComparer.Ordinal);
    private readonly AiOptions _options;
    private readonly IServiceProvider _services;
    private readonly ILogger<ModelRouter> _logger;

    public ModelRouter(IOptions<AiOptions> options, IServiceProvider services, ILogger<ModelRouter> logger)
    {
        _options = options.Value;
        _services = services;
        _logger = logger;
    }

    public bool Supports(ModelRole role) => role switch
    {
        ModelRole.Vision => !string.IsNullOrWhiteSpace(_options.Models.Vision),
        _ => true
    };

    public string ResolveModelId(ModelRole role) => _options.Models.Resolve(role);

    public IChatClient GetClient(ModelRole role = ModelRole.Chat)
    {
        var modelId = ResolveModelId(role);

        return _clients.GetOrAdd(modelId, static (id, state) =>
        {
            state._logger.LogInformation(
                "Creating chat client for provider {Provider} model {ModelId}", state._options.Provider, id);

            var inner = ChatClientFactory.CreateInner(state._options, id, state._services);
            return AiPipeline.Build(inner, state._services);
        }, this);
    }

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

        _clients.Clear();
    }
}
