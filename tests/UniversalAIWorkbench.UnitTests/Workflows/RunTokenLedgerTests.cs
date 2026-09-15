using FluentAssertions;
using UniversalAIWorkbench.Application.Workflows;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Workflows;

/// <summary>
/// Attributing token cost to the step that caused it.
///
/// The whole design rests on deltas rather than on call sites reporting which step they belong to,
/// because no call site reliably knows: one step can make several round trips through a tool-calling
/// conversation, and two steps can run at once.
/// </summary>
public class RunTokenLedgerTests
{
    [Fact]
    public void AStepsCostIsWhatHappenedBetweenItsTwoReadings()
    {
        var ledger = new RunTokenLedger();

        ledger.Add(100, 10);          // before the step
        var start = ledger.Read();

        ledger.Add(40, 4);            // the step itself
        ledger.Add(20, 2);

        var (input, output) = start.Since(ledger.Read());

        input.Should().Be(60);
        output.Should().Be(6);
    }

    [Fact]
    public void AStepWhereNothingReportedUsageRecordsUnknownRatherThanZero()
    {
        // The distinction that matters. Some local providers report no usage at all, and writing
        // zero would file an unmeasured step as one that was free - which is the one direction a
        // cost figure must never be wrong in.
        var ledger = new RunTokenLedger();

        ledger.Add(100, 10);
        var start = ledger.Read();

        var (input, output) = start.Since(ledger.Read());

        input.Should().BeNull();
        output.Should().BeNull();
    }

    [Fact]
    public void ACallReportingNoUsageDoesNotCountAsAReportedCall()
    {
        // Otherwise a provider that always returns null usage would look like it was reporting
        // zeros, and every step would record a confident 0 rather than an honest unknown.
        var ledger = new RunTokenLedger();

        ledger.Add(null, null);

        ledger.ReportedCalls.Should().Be(0);
        ledger.Input.Should().Be(0);
    }

    [Fact]
    public void PartialUsageStillCounts()
    {
        // A provider that reports input but not output has told us something. Treating that as
        // "no usage" would discard a real number.
        var ledger = new RunTokenLedger();

        ledger.Add(50, null);

        ledger.ReportedCalls.Should().Be(1);
        ledger.Input.Should().Be(50);
        ledger.Output.Should().Be(0);
    }

    [Fact]
    public void ConcurrentStepsEachRecordTheirOwnWindow()
    {
        // Two readings taken at different points do not both claim everything the run spent. This
        // is the parallel-step case that previously produced two steps numbered 2.
        var ledger = new RunTokenLedger();

        var stepOne = ledger.Read();
        ledger.Add(10, 1);

        var stepTwo = ledger.Read();
        ledger.Add(5, 1);

        stepOne.Since(ledger.Read()).Should().Be(((long?)15, (long?)2));
        stepTwo.Since(ledger.Read()).Should().Be(((long?)5, (long?)1));
    }

    [Fact]
    public void TheLedgerIsOnlyAmbientInsideItsScope()
    {
        // A chat request is not a run. If the ledger leaked past its scope, one run's tokens would
        // be charged to whatever ran next on the same flow.
        AmbientRunTokens.Current.Should().BeNull();

        var ledger = new RunTokenLedger();

        using (AmbientRunTokens.Use(ledger))
        {
            AmbientRunTokens.Current.Should().BeSameAs(ledger);
        }

        AmbientRunTokens.Current.Should().BeNull();
    }

    [Fact]
    public void NestedScopesRestoreRatherThanClear()
    {
        // The background runner processes one execution after another on the same flow. Clearing
        // instead of restoring would work only by luck of ordering.
        var outer = new RunTokenLedger();
        var inner = new RunTokenLedger();

        using (AmbientRunTokens.Use(outer))
        {
            using (AmbientRunTokens.Use(inner))
            {
                AmbientRunTokens.Current.Should().BeSameAs(inner);
            }

            AmbientRunTokens.Current.Should().BeSameAs(outer);
        }
    }

    [Fact]
    public async Task TheLedgerFlowsIntoAwaitedWork()
    {
        // The point of an AsyncLocal here: a model call made deep inside an agent, several awaits
        // away from the engine, still lands on the right run's ledger.
        var ledger = new RunTokenLedger();

        using (AmbientRunTokens.Use(ledger))
        {
            await Task.Run(async () =>
            {
                await Task.Yield();
                AmbientRunTokens.Current?.Add(7, 3);
            });
        }

        ledger.Input.Should().Be(7);
        ledger.Output.Should().Be(3);
    }
}
