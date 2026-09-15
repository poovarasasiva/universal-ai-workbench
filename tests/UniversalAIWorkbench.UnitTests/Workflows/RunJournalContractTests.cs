using FluentAssertions;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Entities;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Workflows;

/// <summary>
/// The rules the journal and checkpoints must keep, independent of any database.
///
/// The behaviour that matters most - that a resumed run does not repeat completed work - is proved
/// live, by killing the API mid-run and reading the journal afterwards. These pin the smaller rules
/// that are easy to break silently later.
/// </summary>
public class RunJournalContractTests
{
    [Fact]
    public void EveryTerminalEventTypeEndsTheStream()
    {
        // The stream closes on a terminal event because the journal is append-only and nothing
        // further will arrive. A terminal type added later and not listed here would leave clients
        // holding an open connection to a finished run for ever.
        var terminal = new[]
        {
            RunEventType.RunCompleted, RunEventType.RunFailed, RunEventType.RunCancelled
        };

        var nonTerminal = new[]
        {
            RunEventType.RunStarted, RunEventType.StepStarted, RunEventType.StepCompleted,
            RunEventType.StepFailed, RunEventType.PlanRevised, RunEventType.InterruptRaised,
            RunEventType.RunResumed
        };

        // Every declared type is accounted for. This is the assertion that catches a new one.
        terminal.Concat(nonTerminal).Should().BeEquivalentTo(Enum.GetValues<RunEventType>());
    }

    [Fact]
    public void AResumeIsNotAStart()
    {
        // Distinguished deliberately. A run showing two RunStarted events reads as having been run
        // twice, which is exactly what checkpointing exists to prevent - so the history must not
        // describe a successful resume in the words of the failure it avoided.
        RunEventType.RunResumed.Should().NotBe(RunEventType.RunStarted);
    }

    [Fact]
    public void CheckpointStateRoundTripsThroughTheSharedSerializer()
    {
        // A checkpoint written by one version is read by the next - often by a different process
        // entirely, since the point is surviving a restart. Shared options are what keep those two
        // readings the same.
        var plan = new
        {
            Objective = "Find the customer and summarise their orders",
            Steps = new[]
            {
                new { Id = "s1", Status = 2, Result = (string?)"CUST-1001 is Acme Ltd" },
                new { Id = "s2", Status = 0, Result = (string?)null }
            }
        };

        var json = System.Text.Json.JsonSerializer.Serialize(plan, RunStateJson.Options);
        var restored = System.Text.Json.JsonSerializer.Deserialize<RestoredPlan>(
            json, RunStateJson.Options);

        restored.Should().NotBeNull();
        restored!.Steps.Should().HaveCount(2);

        // The part that matters on resume: a step recorded as succeeded stays succeeded, carrying
        // the result a later step depends on.
        restored.Steps[0].Status.Should().Be(2);
        restored.Steps[0].Result.Should().Be("CUST-1001 is Acme Ltd");
        restored.Steps[1].Result.Should().BeNull();
    }

    [Fact]
    public void AJournalEntryCarriesNoPayload()
    {
        // The rule that lets the journal be kept for the life of the run. Payloads live only in the
        // opt-in, self-expiring trace store; the entry points at them and holds none itself.
        var properties = typeof(RunJournalEntry)
            .GetProperties()
            .Select(property => property.Name)
            .ToList();

        properties.Should().BeEquivalentTo(
            ["Sequence", "Type", "Name", "Metadata", "TraceCorrelationId", "At"],
            because: "a new field here would be the moment the journal quietly became a payload store");
    }

    private sealed class RestoredPlan
    {
        public string Objective { get; set; } = string.Empty;
        public List<RestoredStep> Steps { get; set; } = [];
    }

    private sealed class RestoredStep
    {
        public string Id { get; set; } = string.Empty;
        public int Status { get; set; }
        public string? Result { get; set; }
    }
}
