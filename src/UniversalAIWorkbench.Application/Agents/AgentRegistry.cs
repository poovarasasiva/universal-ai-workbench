using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Agents;

/// <summary>
/// The agents this deployment has, built in and configured.
///
/// Built-in definitions are the defaults, not a fixed set: a configured definition with the same
/// name replaces it. That means a deployment can change an agent's instructions or narrow its
/// capabilities without restating every other agent, and without the platform shipping an empty
/// list that everybody has to fill in before anything works.
///
/// Resolved fresh from the options monitor rather than cached, so editing configuration takes
/// effect without a restart. The set is small enough that this costs nothing worth measuring.
/// </summary>
public sealed class AgentRegistry
{
    private readonly IOptionsMonitor<AgentOptions> _options;
    private readonly Modules.ModuleRegistry _modules;
    private readonly ILogger<AgentRegistry> _logger;

    public AgentRegistry(
        IOptionsMonitor<AgentOptions> options,
        Modules.ModuleRegistry modules,
        ILogger<AgentRegistry> logger)
    {
        _options = options;
        _modules = modules;
        _logger = logger;
    }

    /// <summary>Every agent available, configured definitions replacing built-ins by name.</summary>
    public IReadOnlyDictionary<string, AgentDefinition> All()
    {
        var merged = new Dictionary<string, AgentDefinition>(
            BuiltInAgents.Definitions, StringComparer.OrdinalIgnoreCase);

        // Modules sit between the built-ins and configuration: a module may ship an agent the
        // platform does not have, and a deployment may still override it by name without editing
        // the module. Three layers, each able to replace the one beneath it.
        foreach (var definition in _modules.Modules.SelectMany(module => module.Agents))
        {
            merged[definition.Name] = definition;
        }

        foreach (var definition in _options.CurrentValue.Definitions)
        {
            if (string.IsNullOrWhiteSpace(definition.Name))
            {
                _logger.LogWarning("An agent definition has no name and was ignored.");
                continue;
            }

            if (merged.ContainsKey(definition.Name))
            {
                _logger.LogInformation(
                    "Agent '{Agent}' is overridden by configuration.", definition.Name);
            }

            merged[definition.Name] = definition;
        }

        return merged;
    }

    public Result<AgentDefinition> Resolve(string name)
    {
        var all = All();

        return all.TryGetValue(name, out var definition)
            ? Result<AgentDefinition>.Success(definition)
            // Names the agents that do exist. A caller who has mistyped one is usually one
            // character away, and a bare "not found" makes them go and read the configuration.
            : Result<AgentDefinition>.Failure(Error.NotFound(
                "agent.unknown",
                $"No agent named '{name}'. Available: {string.Join(", ", all.Keys.Order())}."));
    }
}
