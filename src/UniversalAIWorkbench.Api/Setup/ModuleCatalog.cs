using UniversalAIWorkbench.Application.Modules;
using UniversalAIWorkbench.Modules.HrPolicy;

namespace UniversalAIWorkbench.Api.Setup;

/// <summary>
/// The one place that names the modules this deployment can run. To add a module: reference its
/// project and add it to <see cref="Available"/>. To remove one without a rebuild: set
/// Modules:{name}:Enabled to false.
/// </summary>
public static class ModuleCatalog
{
    public static IReadOnlyList<IWorkbenchModule> Available() => [new HrPolicyModule()];

    /// <summary>A module is on unless configuration switches it off.</summary>
    public static IReadOnlyList<IWorkbenchModule> Enabled(
        IConfiguration configuration, IEnumerable<IWorkbenchModule> available) =>
        [.. available.Where(module => configuration.GetValue($"Modules:{module.Name}:Enabled", true))];
}
