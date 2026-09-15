using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Security;

namespace UniversalAIWorkbench.Application.Modules;

/// <summary>
/// A self-contained slice of the platform: its capabilities, its permissions, its agents.
///
/// The problem it solves is that "the platform" and "the demo business domain" were the same
/// codebase. Orders, customers and incidents were core concerns - their permissions were constants
/// in Domain, their capabilities registered by name in the infrastructure extension method, and
/// their intents were values in an enum the router switched on. Adapting the platform to an
/// organisation that has none of those things meant deleting parts of the product.
///
/// A module contributes what it needs and core contributes nothing on its behalf. The test of that
/// is mechanical and is worth stating as an acceptance criterion: **adding a module must change no
/// file in core.**
///
/// What a module deliberately cannot do:
///
/// - It cannot bypass the capability gate. Its capabilities are registered like any other and are
///   authorized, policy-checked, approval-gated and audited by the same code.
/// - It cannot grant itself permissions. It *declares* them; which roles hold them stays a
///   deployment decision in configuration.
/// - It cannot widen a limit. Workflow budgets and tool allow-lists are enforced by the engine.
///
/// Registration is ordinary DI, not assembly scanning or plugin loading from disk. A module is a
/// class somebody referenced on purpose; discovering them by convention would make the platform's
/// surface depend on what happened to be in the output directory.
/// </summary>
public interface IWorkbenchModule
{
    /// <summary>
    /// Stable name, used in logs and in permission ownership. Lower-case, no spaces.
    /// </summary>
    string Name { get; }

    /// <summary>What this module is for, in one line.</summary>
    string Description { get; }

    /// <summary>
    /// Permissions this module defines.
    ///
    /// Declaring is not granting. A permission appearing here means the platform knows it exists,
    /// so a capability may require it and an operator may grant it - not that anybody holds it.
    /// </summary>
    IReadOnlyCollection<PermissionDescriptor> Permissions => [];

    /// <summary>
    /// Agents this module ships, merged with the built-ins and overridable by configuration in the
    /// same way.
    /// </summary>
    IReadOnlyCollection<AgentDefinition> Agents => [];

    /// <summary>
    /// Registers the module's services - its capabilities above all.
    ///
    /// Called once at startup with the same container everything else uses, so a module's
    /// capability is indistinguishable from a first-party one by the time anything invokes it.
    /// That is the point: there is one execution path, and a module joins it rather than
    /// paralleling it.
    /// </summary>
    void ConfigureServices(IServiceCollection services)
    {
    }
}

/// <summary>
/// The modules this deployment has.
///
/// A registry rather than a list so the composition root asks one question - "what is installed?" -
/// and so a module's permissions and agents can be collected without every consumer knowing how
/// modules are registered.
/// </summary>
public sealed class ModuleRegistry
{
    public ModuleRegistry(IEnumerable<IWorkbenchModule> modules)
    {
        Modules = modules.ToList();

        var duplicate = Modules
            .GroupBy(module => module.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);

        if (duplicate is not null)
        {
            // Two modules under one name would make permission ownership meaningless, which is the
            // one thing the name is load-bearing for.
            throw new InvalidOperationException(
                $"Two modules are both named '{duplicate.Key}'. Module names must be unique.");
        }
    }

    public IReadOnlyCollection<IWorkbenchModule> Modules { get; }
}

/// <summary>
/// Exposes a module's declared permissions to the permission registry.
///
/// A separate adapter rather than making <see cref="IWorkbenchModule"/> an
/// <see cref="IPermissionSource"/> directly, because the two are asked different questions at
/// different times: the permission registry is built during startup validation, while a module
/// itself is a description of a feature.
/// </summary>
public sealed class ModulePermissionSource : IPermissionSource
{
    public ModulePermissionSource(ModuleRegistry modules) =>
        Permissions = modules.Modules
            .SelectMany(module => module.Permissions.Select(permission => permission with
            {
                // Stamped with the owner here rather than trusted from the declaration, so a
                // module cannot attribute its permission to the platform or to another module.
                Module = module.Name
            }))
            .ToList();

    public IReadOnlyCollection<PermissionDescriptor> Permissions { get; }
}
