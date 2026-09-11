using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Capabilities;

/// <summary>
/// The set of capabilities the platform can execute. Registration happens once at startup from DI,
/// so the available surface is fixed at process start and cannot be extended at runtime by
/// anything the model says or does.
/// </summary>
public sealed class CapabilityRegistry
{
    private readonly IReadOnlyDictionary<string, ICapability> _capabilities;

    public CapabilityRegistry(IEnumerable<ICapability> capabilities)
    {
        var map = new Dictionary<string, ICapability>(StringComparer.Ordinal);

        foreach (var capability in capabilities)
        {
            var name = capability.Descriptor.Name;

            if (!map.TryAdd(name, capability))
            {
                // Two capabilities answering to one name would make authorization ambiguous:
                // the model asks for a name, and the platform must know exactly what runs.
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
