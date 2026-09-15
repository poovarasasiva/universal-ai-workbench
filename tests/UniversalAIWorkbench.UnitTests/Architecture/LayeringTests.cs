using System.Reflection;
using FluentAssertions;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Architecture;

/// <summary>
/// The dependency rule, enforced rather than described.
///
/// Dependencies point inward: Domain knows nothing, Application knows Domain, AI and Infrastructure
/// know Application, and the API composes them. That has been written in the docs since the start,
/// and until now nothing checked it - so it held by habit, and habit is not a boundary.
///
/// The check that matters most is the ports one. `ITenantProvider` and `IDocumentStorage` were both
/// declared inside Infrastructure, beside the adapters that implement them. A port declared by its
/// own adapter is not a port: substituting one meant referencing the project you were trying to
/// substitute, so the layer that says what the platform needs depended on one particular way of
/// providing it.
/// </summary>
public class LayeringTests
{
    [Fact]
    public void DomainDependsOnNoOtherProjectInTheSolution()
    {
        // The innermost layer. A reference out of Domain would mean the entities knew about the
        // database or the model provider, and every layering argument after that is lost.
        Referenced(typeof(Domain.Entities.Order).Assembly)
            .Should().BeEmpty(because: "Domain is the innermost layer and depends on nothing here");
    }

    [Fact]
    public void ApplicationDependsOnDomainOnly()
    {
        // Specifically: not on Infrastructure and not on AI. Application decides what the platform
        // does; those two decide how, and a dependency this way round makes the how unswappable.
        Referenced(typeof(Application.Capabilities.ICapability).Assembly)
            .Should().BeEquivalentTo(["UniversalAIWorkbench.Domain"]);
    }

    [Fact]
    public void ApplicationDeclaresItsOwnPorts()
    {
        // The regression this exists to prevent. Both of these used to live in Infrastructure.
        var application = typeof(Application.Capabilities.ICapability).Assembly;

        application.GetType("UniversalAIWorkbench.Application.Persistence.ITenantProvider")
            .Should().NotBeNull(because: "a port declared by its adapter cannot be substituted");

        application.GetType("UniversalAIWorkbench.Application.Storage.IDocumentStorage")
            .Should().NotBeNull(because: "a port declared by its adapter cannot be substituted");
    }

    [Fact]
    public void InfrastructureDoesNotDependOnTheAiProject()
    {
        // They are siblings. Persistence has no business knowing about model providers, and a
        // reference either way makes one of them impossible to use without the other.
        Referenced(typeof(Infrastructure.Persistence.WorkbenchDbContext).Assembly)
            .Should().NotContain("UniversalAIWorkbench.AI");
    }

    [Fact]
    public void TheAiProjectDoesNotDependOnInfrastructure()
    {
        Referenced(typeof(AI.Agents.IntentRouter).Assembly)
            .Should().NotContain("UniversalAIWorkbench.Infrastructure");
    }

    [Fact]
    public void AModuleDependsOnApplicationOnly()
    {
        // The boundary the module system is for. A module describes what it can do in terms the
        // platform already defines; it must not reach into persistence, the model pipeline, or the
        // API. A reference to any of those would mean a module could only run inside this exact
        // deployment, which is the opposite of the point.
        Referenced(typeof(Modules.HrPolicy.HrPolicyModule).Assembly)
            .Should().BeEquivalentTo(
                ["UniversalAIWorkbench.Application", "UniversalAIWorkbench.Domain"],
                because: "a module must not depend on Infrastructure, AI or the API");
    }

    [Fact]
    public void CoreDoesNotDependOnAnyModule()
    {
        // The direction that actually matters. If Application or AI referenced a module, removing
        // that module would break the platform - and "the platform works without this domain" is
        // the claim the whole exercise exists to make true.
        foreach (var assembly in new[]
                 {
                     typeof(Application.Capabilities.ICapability).Assembly,
                     typeof(AI.Agents.IntentRouter).Assembly,
                     typeof(Infrastructure.Persistence.WorkbenchDbContext).Assembly
                 })
        {
            Referenced(assembly).Should().NotContain(
                name => name.Contains("Modules.", StringComparison.Ordinal),
                because: $"{assembly.GetName().Name} must work with no modules installed");
        }
    }

    /// <summary>
    /// Assemblies from this solution that the given one references.
    ///
    /// Reflection over the compiled output rather than parsing csproj files: a project reference
    /// that nothing uses is harmless, and one acquired transitively is still a real dependency.
    /// This measures what was actually linked.
    /// </summary>
    private static IEnumerable<string> Referenced(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => name.StartsWith("UniversalAIWorkbench", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
}
