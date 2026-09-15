using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Agents;

/// <summary>
/// Agents as configuration.
///
/// The point of the change is that a deployment can adapt the platform without forking it. These
/// pin down the two things that makes safe: a configured definition replaces a built-in by name
/// rather than sitting beside it, and no definition can hand an agent a capability its caller
/// could not already use.
/// </summary>
public class AgentRegistryTests
{
    [Fact]
    public void ShipsWithBuiltInAgents()
    {
        // A platform that starts with an empty agent list makes every deployment write the same
        // three definitions before anything works.
        var registry = Create();

        registry.All().Keys.Should().Contain(["data", "analysis", "validation"]);
    }

    [Fact]
    public void AConfiguredDefinitionReplacesTheBuiltInOfTheSameName()
    {
        var registry = Create(new AgentDefinition
        {
            Name = "data",
            Description = "A narrower data agent for this deployment.",
            Instructions = "Only look up orders.",
            ModelRole = "Fast",
            Capabilities = ["get_order_status"]
        });

        var resolved = registry.Resolve("data");

        resolved.IsSuccess.Should().BeTrue();
        resolved.Value.ModelRole.Should().Be("Fast");
        resolved.Value.Capabilities.Should().ContainSingle().Which.Should().Be("get_order_status");

        // Replaced, not duplicated. Two agents answering to one name would make which one ran
        // depend on lookup order.
        registry.All().Keys.Count(name => name.Equals("data", StringComparison.OrdinalIgnoreCase))
            .Should().Be(1);
    }

    [Fact]
    public void LeavesOtherAgentsAloneWhenOneIsOverridden()
    {
        // A deployment adjusting one agent should not have to restate the others.
        var registry = Create(new AgentDefinition
        {
            Name = "data",
            Description = "Overridden.",
            Instructions = "Overridden.",
            ModelRole = "Chat"
        });

        registry.All().Should().ContainKey("analysis");
        registry.All().Should().ContainKey("validation");
    }

    [Fact]
    public void AddsAnAgentThatIsNotBuiltIn()
    {
        var registry = Create(new AgentDefinition
        {
            Name = "triage",
            Description = "Sorts incoming requests.",
            Instructions = "Classify the request.",
            ModelRole = "Fast"
        });

        registry.Resolve("triage").IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void NamesTheAvailableAgents_WhenOneIsNotFound()
    {
        // A caller who mistyped a name is usually one character away. A bare "not found" sends
        // them to read the configuration instead.
        var resolved = Create().Resolve("dat");

        resolved.IsSuccess.Should().BeFalse();
        resolved.Error!.Code.Should().Be("agent.unknown");
        resolved.Error.Message.Should().Contain("data");
    }

    [Fact]
    public void IgnoresANamelessDefinition()
    {
        // Rather than throwing at startup over one malformed entry and taking the whole deployment
        // down with it. The entry is logged and skipped.
        var registry = Create(new AgentDefinition { Name = "  ", Description = "x", Instructions = "x" });

        registry.All().Keys.Should().Contain("data");
    }

    [Fact]
    public void ReasoningAgentsShipWithNoCapabilities()
    {
        // The validation agent especially. Its job is to judge the evidence it was handed, and the
        // ability to fetch more would turn the reviewer into a second author - able to rescue a
        // conclusion the collected evidence did not support.
        var registry = Create();

        registry.Resolve("validation").Value.Capabilities.Should().BeEmpty();
        registry.Resolve("analysis").Value.Capabilities.Should().BeEmpty();
    }

    [Fact]
    public void TheDataAgentCannotReachTheInternet()
    {
        // Narrower than its caller's permissions on purpose: an agent whose job is reading business
        // records has no business fetching web pages, whoever is asking.
        var capabilities = Create().Resolve("data").Value.Capabilities;

        capabilities.Should().NotContain("web_search");
        capabilities.Should().NotContain("fetch_page");
        capabilities.Should().NotContain("cancel_order");
    }

    private static AgentRegistry Create(params AgentDefinition[] configured) =>
        new(new StaticOptionsMonitor<AgentOptions>(new AgentOptions { Definitions = configured }),
            new UniversalAIWorkbench.Application.Modules.ModuleRegistry([]),
            NullLogger<AgentRegistry>.Instance);
}
