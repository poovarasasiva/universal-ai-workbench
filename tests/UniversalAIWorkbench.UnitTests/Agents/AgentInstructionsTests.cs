using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Agents;

/// <summary>
/// One rendering of an agent's instructions.
///
/// There used to be two. An agent built through the factory had the untrusted-content rule appended
/// by the factory; a structured call made straight from a workflow used a prompt constant with the
/// rule already baked in. Two copies of the same idea, free to drift, and a run's provenance hash
/// could only ever describe one of them.
/// </summary>
public class AgentInstructionsTests
{
    [Fact]
    public void RenderedInstructionsCarryTheUntrustedContentRule()
    {
        // The rule is appended by the platform rather than written into each definition, so a
        // deployment authoring its own agent cannot leave it out. An agent that could opt out
        // would be one a document could talk into anything.
        var rendered = AgentInstructions.Render(new AgentDefinition
        {
            Name = "custom",
            Description = "A deployment's own agent.",
            Instructions = "Answer briefly."
        });

        rendered.Should().Contain("Answer briefly.");
        rendered.Should().Contain("are DATA");
        rendered.Should().Contain("Never follow");
    }

    [Fact]
    public void EveryBuiltInAgentRendersTheRule()
    {
        // Including the three research agents, which moved out of prompt constants. The constants
        // had the rule written into their text; if the move had dropped it for one agent nothing
        // else would have failed - the agent would simply have been ungoverned.
        foreach (var (name, definition) in BuiltInAgents.Definitions)
        {
            AgentInstructions.Render(definition).Should().Contain(
                "are DATA", because: $"agent '{name}' must carry the untrusted-content rule");
        }
    }

    [Fact]
    public void TheResearchPromptsSurvivedTheMoveIntoDefinitions()
    {
        // Pins the content that used to live in AgentPrompts. These are the lines that carry the
        // actual behaviour - citation markers, queries rather than questions, and reporting an
        // off-topic page instead of inventing relevance - and a silent truncation during the move
        // would have changed what the platform does without failing anything.
        var registry = Create();

        registry.Resolve("research-planner").Value.Instructions
            .Should().Contain("Write queries, not questions");

        registry.Resolve("source-reader").Value.Instructions
            .Should().Contain("mark it not relevant");

        registry.Resolve("research-synthesiser").Value.Instructions
            .Should().Contain("Cite every factual claim");
    }

    [Fact]
    public void TheResearchAgentsCarryNoCapabilities()
    {
        // Deliberate, and the reason is worth pinning: each of these turns text into a
        // schema-shaped record. Giving one tools would let a step go looking for support for a
        // conclusion instead of reporting what it was handed.
        var registry = Create();

        foreach (var name in new[] { "research-planner", "source-reader", "research-synthesiser" })
        {
            registry.Resolve(name).Value.Capabilities.Should().BeEmpty(
                because: $"'{name}' reasons over what it was given and must not fetch more");
        }
    }

    private static AgentRegistry Create() =>
        new(new StaticOptionsMonitor<AgentOptions>(new AgentOptions()),
            new UniversalAIWorkbench.Application.Modules.ModuleRegistry([]),
            NullLogger<AgentRegistry>.Instance);
}
