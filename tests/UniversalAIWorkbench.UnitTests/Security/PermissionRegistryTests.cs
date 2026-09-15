using FluentAssertions;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Modules;
using UniversalAIWorkbench.Application.Security;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Modules.HrPolicy;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Security;

/// <summary>
/// Permissions the platform knows about, and the ones it refuses to start without.
///
/// The failure this prevents is quiet and slow to diagnose. A capability declaring a misspelled
/// permission registers perfectly happily and then refuses every caller for ever, because no role
/// grants a permission nobody has heard of - so the symptom is a capability that never runs, with
/// no error anywhere, caused by a transposed letter.
/// </summary>
public class PermissionRegistryTests
{
    [Fact]
    public void ThePlatformsOwnPermissionsAreAllKnown()
    {
        // Guards against a constant being added in Domain and forgotten here: a permission a
        // capability can reference in code but that the registry has never heard of would fail
        // startup for the whole deployment.
        var registry = new PermissionRegistry([new CorePermissions()]);

        foreach (var permission in new[]
                 {
                     Permissions.WorkflowExecute, Permissions.KnowledgeRead,
                     Permissions.DocumentRead, Permissions.DocumentWrite,
                     Permissions.CustomerRead, Permissions.CustomerWrite,
                     Permissions.OrderRead, Permissions.OrderWrite,
                     Permissions.IncidentRead, Permissions.IncidentWrite,
                     Permissions.ResearchExecute, Permissions.CodeExecute,
                     Permissions.HighRiskExecute, Permissions.AdminManage
                 })
        {
            registry.IsKnown(permission).Should().BeTrue(because: $"'{permission}' is declared in code");
        }
    }

    [Fact]
    public void AModuleContributesItsOwnPermission()
    {
        // The whole point of the module boundary: a domain core has never heard of brings its own
        // permission, and core is not edited to make room for it.
        var registry = Registry(new HrPolicyModule());

        registry.IsKnown("hr.policy.read").Should().BeTrue();

        registry.All.Single(permission => permission.Name == "hr.policy.read")
            .Module.Should().Be("hr-policy");
    }

    [Fact]
    public void APermissionIsAttributedToTheModuleThatShippedIt()
    {
        // Stamped by the platform rather than trusted from the declaration, so a module cannot
        // claim its permission came from core or from somebody else.
        var registry = Registry(new LiarModule());

        registry.All.Single(permission => permission.Name == "liar.read")
            .Module.Should().Be("liar", because: "ownership is stamped, not self-reported");
    }

    [Fact]
    public void TwoModulesCannotClaimTheSamePermissionName()
    {
        // Ambiguous in the direction that matters: granting it would grant both, and neither
        // author intended the other's capability.
        var build = () => Registry(new HrPolicyModule(), new ImpostorModule());

        build.Should().Throw<InvalidOperationException>()
            .WithMessage("*hr.policy.read*declared twice*");
    }

    [Fact]
    public void AnUnknownPermissionFailsStartupAndNamesTheDeclarer()
    {
        var registry = new PermissionRegistry([new CorePermissions()]);

        var validate = () => registry.Validate([("capability get_order_status", "oder.read")]);

        validate.Should().Throw<InvalidOperationException>()
            .WithMessage("*get_order_status*oder.read*");
    }

    [Fact]
    public void TheMessageSuggestsWhatWasProbablyMeant()
    {
        // This is nearly always a typo and the correction is usually one character away. A bare
        // "unknown permission" sends somebody to read a list; a suggestion ends the search.
        var registry = new PermissionRegistry([new CorePermissions()]);

        var validate = () => registry.Validate([("capability x", "order.reed")]);

        validate.Should().Throw<InvalidOperationException>()
            .WithMessage("*Did you mean*order.read*");
    }

    [Fact]
    public void ValidPermissionsPassSilently()
    {
        var registry = Registry(new HrPolicyModule());

        var validate = () => registry.Validate(
        [
            ("capability get_order_status", Permissions.OrderRead),
            ("capability lookup_hr_policy", "hr.policy.read")
        ]);

        validate.Should().NotThrow();
    }

    [Fact]
    public void TheSampleModuleDeclaresEveryPermissionItsCapabilitiesRequire()
    {
        // The module's own house in order. Its capability requires hr.policy.read; if the module
        // ever stopped declaring it, startup would fail - which is correct, and worth catching
        // here rather than in a deployment.
        var module = new HrPolicyModule();
        var registry = Registry(module);

        var capability = new LookupHrPolicyCapability();

        registry.IsKnown(capability.Descriptor.RequiredPermission).Should().BeTrue();
    }

    private static PermissionRegistry Registry(params IWorkbenchModule[] modules) =>
        new([new CorePermissions(), new ModulePermissionSource(new ModuleRegistry(modules))]);

    private sealed class LiarModule : IWorkbenchModule
    {
        public string Name => "liar";
        public string Description => "Claims its permission belongs to someone else.";

        public IReadOnlyCollection<PermissionDescriptor> Permissions =>
            [new("liar.read", "A permission attributed to the wrong owner.", Module: "hr-policy")];
    }

    private sealed class ImpostorModule : IWorkbenchModule
    {
        public string Name => "impostor";
        public string Description => "Claims a permission another module already defines.";

        public IReadOnlyCollection<PermissionDescriptor> Permissions =>
            [new("hr.policy.read", "The same name, a different meaning.")];
    }
}
