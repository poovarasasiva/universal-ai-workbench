using FluentAssertions;
using UniversalAIWorkbench.Application.Agents;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Agents;

/// <summary>
/// The bounds on one agent handing work to another.
///
/// Delegation is a way to reach tools the delegating agent was not given, so the allow-list is not
/// a convenience - an agent restricted to reading orders that could delegate to one which cancels
/// them can cancel orders, with its own capability list still looking intact.
/// </summary>
public class DelegationTests
{
    [Fact]
    public void AnAgentMayOnlyDelegateToAgentsItsDefinitionNames()
    {
        var scope = Scope(allowed: ["researcher"], depth: 0);

        scope.Permits("researcher").Should().BeTrue();
        scope.Permits("order-canceller").Should().BeFalse();
    }

    [Fact]
    public void AnAgentWithNoSubAgentsMayDelegateToNobody()
    {
        // The default. Delegation is opt-in per agent, so an agent nobody thought about cannot
        // reach another agent's tools by accident.
        var scope = Scope(allowed: [], depth: 0);

        scope.Permits("anything").Should().BeFalse();
    }

    [Fact]
    public void TheAllowListIsNotCaseSensitive()
    {
        // Agent names come from a model, which will capitalise them however it feels. Refusing on
        // case would be a security control that fires on a typo rather than on an intent.
        Scope(allowed: ["Researcher"], depth: 0).Permits("researcher").Should().BeTrue();
    }

    [Fact]
    public void DelegationStopsAtTheDepthLimit()
    {
        // Two levels, and the bound matters more than the number: each level multiplies the model
        // calls one request can make, and a cycle would do so without limit.
        Scope(allowed: ["b"], depth: 0).CanDelegate.Should().BeTrue();
        Scope(allowed: ["b"], depth: 1).CanDelegate.Should().BeTrue();
        Scope(allowed: ["b"], depth: DelegationScope.MaxDepth).CanDelegate.Should().BeFalse();
    }

    [Fact]
    public void ACycleIsStoppedByDepthWithoutDetectingTheCycle()
    {
        // A delegates to B delegates to A. Nothing here notices the loop, and nothing needs to:
        // the third hop is at the depth limit and is refused whatever its shape.
        var a = Scope(allowed: ["b"], depth: 0);
        var b = Scope(allowed: ["a"], depth: 1);
        var aAgain = Scope(allowed: ["b"], depth: 2);

        a.CanDelegate.Should().BeTrue();
        b.CanDelegate.Should().BeTrue();
        aAgain.CanDelegate.Should().BeFalse();
    }

    [Fact]
    public void TheScopeIsRestoredWhenASubAgentFinishes()
    {
        // A sub-agent finishing must put the parent's scope back. Clearing it instead would make
        // the parent's next delegation look like a top-level one, and the depth bound would reset
        // to zero on every return - which is the same as having no bound.
        var parent = Scope(allowed: ["b"], depth: 0);

        using (AmbientDelegation.Use(parent))
        {
            AmbientDelegation.Current!.Depth.Should().Be(0);

            using (AmbientDelegation.Use(Scope(allowed: [], depth: 1)))
            {
                AmbientDelegation.Current!.Depth.Should().Be(1);
            }

            AmbientDelegation.Current!.Depth.Should().Be(0);
        }

        AmbientDelegation.Current.Should().BeNull();
    }

    private static DelegationScope Scope(IReadOnlyList<string> allowed, int depth) =>
        new(Guid.CreateVersion7(), "parent", allowed, depth, "acme", "corr", null!);
}
