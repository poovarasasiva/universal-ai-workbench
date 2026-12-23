using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Modules;
using UniversalAIWorkbench.Application.Security;

namespace UniversalAIWorkbench.Api.Setup;

internal static class ModuleSetup
{
    /// <summary>Registers the enabled modules, then the registries that collect what they declare.</summary>
    public static void AddWorkbenchModules(this WebApplicationBuilder builder)
    {
        // The list of modules that exist is in ModuleCatalog; configuration says which are switched on.
        var modules = ModuleCatalog.Enabled(builder.Configuration, ModuleCatalog.Available());

        foreach (var module in modules)
        {
            builder.Services.AddSingleton(module);

            // Each module registers its own services - capabilities above all - into the same container
            // everything else uses. By the time anything invokes one, a module's capability is
            // indistinguishable from a first-party one, which is the whole point.
            module.ConfigureServices(builder.Services);
        }

        builder.Services.AddSingleton<ModuleRegistry>();
        builder.Services.AddSingleton<IPermissionSource, CorePermissions>();
        builder.Services.AddSingleton<IPermissionSource, ModulePermissionSource>();
        builder.Services.AddSingleton<PermissionRegistry>();

        builder.Services.AddSingleton<UniversalAIWorkbench.Application.Agents.AgentRegistry>();

        // Stateless: it resolves a definition and renders it. The per-run provenance it reports to is
        // ambient, so this needs no lifetime of its own.
        builder.Services.AddSingleton<UniversalAIWorkbench.Application.Agents.AgentPromptResolver>();
    }
}
