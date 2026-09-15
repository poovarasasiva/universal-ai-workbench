using FluentAssertions;
using UniversalAIWorkbench.Application.Agents;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Agents;

/// <summary>
/// What produced a run's answer.
///
/// The question this exists to answer is asked weeks later, about an answer somebody disputes:
/// which agent, which prompt, which model, which index. A version number alone cannot answer it,
/// because a version is written by hand and a config edit does not move it.
/// </summary>
public class RunProvenanceTests
{
    [Fact]
    public void NothingRecordedIsNullRatherThanAnEmptyRecord()
    {
        // Null reads as "not recorded". An empty record reads as an assertion that nothing ran,
        // which is a different and usually false claim.
        new RunProvenanceCollector().Snapshot().Should().BeNull();
    }

    [Fact]
    public void AnAgentUsedManyTimesIsRecordedOnce()
    {
        var collector = new RunProvenanceCollector();
        var definition = Definition("data", "Look things up.");

        for (var call = 0; call < 12; call++)
        {
            collector.RecordAgent(definition, AgentInstructions.Render(definition));
        }

        collector.Snapshot()!.Agents.Should().ContainSingle();
    }

    [Fact]
    public void EditingTheInstructionsChangesTheHash()
    {
        // The acceptance criterion for this feature, and the reason the hash exists at all: a
        // deployment edits an agent's instructions in configuration without touching its version,
        // and the next run must show that something changed.
        var before = Definition("data", "Look things up.");
        var after = Definition("data", "Look things up, briefly.");

        var first = new RunProvenanceCollector();
        first.RecordAgent(before, AgentInstructions.Render(before));

        var second = new RunProvenanceCollector();
        second.RecordAgent(after, AgentInstructions.Render(after));

        var hashBefore = first.Snapshot()!.Agents[0].InstructionsHash;
        var hashAfter = second.Snapshot()!.Agents[0].InstructionsHash;

        hashAfter.Should().NotBe(hashBefore);

        // The version is unchanged, which is exactly why the hash is the thing worth recording.
        second.Snapshot()!.Agents[0].Version.Should().Be(first.Snapshot()!.Agents[0].Version);
    }

    [Fact]
    public void AnAgentEditedMidRunIsRecordedAsBothVersionsItRanAs()
    {
        // Definitions are re-read from configuration, so this is possible. Collapsing the two
        // would hide precisely the edit provenance exists to catch.
        var collector = new RunProvenanceCollector();

        var before = Definition("data", "Look things up.");
        var after = Definition("data", "Look things up, briefly.");

        collector.RecordAgent(before, AgentInstructions.Render(before));
        collector.RecordAgent(after, AgentInstructions.Render(after));

        collector.Snapshot()!.Agents.Should().HaveCount(2);
    }

    [Fact]
    public void TheHashCoversTheRenderedTextIncludingTheUntrustedRule()
    {
        // The hash must describe what the model actually received. Hashing the definition's raw
        // instructions would leave the appended safety rule outside the record, so a change to it
        // would be invisible in every run's provenance.
        var definition = Definition("data", "Look things up.");
        var rendered = AgentInstructions.Render(definition);

        var collector = new RunProvenanceCollector();
        collector.RecordAgent(definition, rendered);

        collector.Snapshot()!.Agents[0].InstructionsHash
            .Should().Be(RunProvenanceCollector.Hash(rendered));

        RunProvenanceCollector.Hash(rendered)
            .Should().NotBe(RunProvenanceCollector.Hash(definition.Instructions));
    }

    [Fact]
    public void ItSurvivesARoundTripThroughJson()
    {
        // It is stored as JSON in a column and read back by the API, so the round trip is the
        // path every reader takes.
        var collector = new RunProvenanceCollector();
        var definition = Definition("data", "Look things up.");

        collector.RecordAgent(definition, AgentInstructions.Render(definition));
        collector.RecordModel("Chat", "qwen2.5:1.5b");
        collector.RecordEmbeddingVersion("v1");

        var restored = RunProvenance.FromJson(collector.Snapshot()!.ToJson());

        restored.Should().NotBeNull();
        restored!.Agents.Should().ContainSingle(agent => agent.Name == "data");
        restored.Models["Chat"].Should().Be("qwen2.5:1.5b");
        restored.EmbeddingVersion.Should().Be("v1");
    }

    [Fact]
    public void AbsentProvenanceReadsBackAsNull()
    {
        // Every run recorded before this feature existed has a null column, and those must not
        // become an empty record that claims nothing ran.
        RunProvenance.FromJson(null).Should().BeNull();
        RunProvenance.FromJson("").Should().BeNull();
    }

    [Fact]
    public void TheCollectorIsOnlyAmbientInsideItsScope()
    {
        AmbientRunProvenance.Current.Should().BeNull();

        var collector = new RunProvenanceCollector();

        using (AmbientRunProvenance.Use(collector))
        {
            AmbientRunProvenance.Current.Should().BeSameAs(collector);
        }

        AmbientRunProvenance.Current.Should().BeNull();
    }

    private static AgentDefinition Definition(string name, string instructions) => new()
    {
        Name = name,
        Description = "An agent used by the tests.",
        Instructions = instructions,
        ModelRole = "Chat",
        Version = "v1"
    };
}
