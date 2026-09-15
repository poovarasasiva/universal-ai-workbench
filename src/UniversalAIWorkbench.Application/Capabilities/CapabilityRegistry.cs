using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Capabilities;

/// <summary>
/// Somewhere capabilities come from.
///
/// Two exist. The static source is DI registration, fixed at startup, and is where every
/// first-party capability lives. The external source connects to allow-listed MCP servers, which
/// cannot happen during service registration because it needs the network and may fail.
///
/// The interface exists because of that second case, not for symmetry: without it, either the
/// registry knows about MCP - putting a network dependency inside the thing that answers "what can
/// this platform do" - or external tools stay outside the capability gate, which is the hole this
/// change closes.
/// </summary>
public interface ICapabilitySource
{
    /// <summary>Capabilities available from this source right now.</summary>
    IReadOnlyCollection<ICapability> Capabilities { get; }
}

/// <summary>
/// Capabilities registered in DI.
///
/// Scoped, like the capabilities themselves - most of them reach the database, so they belong to a
/// request rather than to the process.
/// </summary>
public sealed class StaticCapabilitySource : ICapabilitySource
{
    public StaticCapabilitySource(IEnumerable<ICapability> capabilities) =>
        Capabilities = capabilities.ToList();

    public IReadOnlyCollection<ICapability> Capabilities { get; }
}

/// <summary>
/// The set of capabilities the platform can execute.
///
/// Composed from sources rather than straight from DI, which is what lets external MCP tools be
/// capabilities at all: connecting to a server is asynchronous and may fail, so those cannot be
/// present at service-registration time the way first-party capabilities are.
///
/// What has not changed is the property that matters. The surface is still fixed by configuration
/// an operator wrote and connections the platform chose to make - never by a model, a request, or a
/// remote party's suggestion. A server can advertise whatever it likes; only allow-listed tools
/// become capabilities, and each arrives with the risk and permission an operator gave it.
///
/// Built once per scope and immutable within it, so a request cannot see the surface change
/// underneath it mid-call. A later request picks up any external tools that have connected since.
/// </summary>
public sealed class CapabilityRegistry
{
    private readonly IReadOnlyDictionary<string, ICapability> _capabilities;

    public CapabilityRegistry(IEnumerable<ICapabilitySource> sources)
    {
        var map = new Dictionary<string, ICapability>(StringComparer.Ordinal);

        foreach (var capability in sources.SelectMany(source => source.Capabilities))
        {
            var name = capability.Descriptor.Name;

            if (!map.TryAdd(name, capability))
            {
                // Two capabilities answering to one name would make authorization ambiguous: the
                // model asks for a name, and the platform must know exactly what runs. External
                // tools are namespaced with their server name, so a collision can only be a
                // first-party mistake - worth failing on rather than resolving by whichever
                // source happened to be enumerated first.
                throw new InvalidOperationException(
                    $"Duplicate capability name '{name}'. Capability names must be unique.");
            }
        }

        _capabilities = map;
    }

    public IReadOnlyCollection<CapabilityDescriptor> Descriptors =>
        _capabilities.Values.Select(capability => capability.Descriptor).ToList();

    public Result<ICapability> Resolve(string name) =>
        _capabilities.TryGetValue(name, out var capability)
            ? Result<ICapability>.Success(capability)
            : Error.NotFound("capability.unknown", $"No capability named '{name}' is registered.");

    /// <summary>Capabilities eligible for the MCP server surface. Opt-in per capability.</summary>
    public IEnumerable<ICapability> McpExposed =>
        _capabilities.Values.Where(capability => capability.Descriptor.ExposeViaMcp);
}
