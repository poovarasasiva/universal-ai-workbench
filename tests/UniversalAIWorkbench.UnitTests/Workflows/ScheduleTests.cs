using FluentAssertions;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Domain.Entities;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Workflows;

/// <summary>
/// When a schedule is next due.
///
/// Schedule arithmetic looks trivial and is not. Daylight saving, the 29th of February and
/// "the last Friday of the month" are where hand-rolled versions quietly fire twice or not at all,
/// which is why this uses a cron library and evaluates in UTC - and why these tests check the
/// edges rather than the happy path.
/// </summary>
public class ScheduleTests
{
    [Fact]
    public void ComputesTheNextOccurrence()
    {
        var next = ScheduleService.NextOccurrence(
            Schedule("0 3 * * *"),
            new DateTimeOffset(2026, 9, 16, 10, 0, 0, TimeSpan.Zero));

        next.Should().Be(new DateTimeOffset(2026, 9, 17, 3, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void EvaluatesInUtcRegardlessOfWhereItRuns()
    {
        // A schedule that followed the server's local time would fire twice on one night a year
        // and not at all on another - and those are exactly the nights nobody is watching.
        //
        // This is a UTC instant in a month when much of the world is on summer time, so a local
        // interpretation would land an hour out.
        var next = ScheduleService.NextOccurrence(
            Schedule("0 12 * * *"),
            new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero));

        next.Should().Be(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void HandlesTheTwentyNinthOfFebruary()
    {
        // 2027 is not a leap year, so the next occurrence after February 2027 is in 2028. A naive
        // "add a month" would produce the 1st of March, every year, silently.
        var next = ScheduleService.NextOccurrence(
            Schedule("0 0 29 2 *"),
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));

        next.Should().Be(new DateTimeOffset(2028, 2, 29, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void AMalformedExpressionDisablesTheScheduleRatherThanThrowing()
    {
        // The sweep handles every due schedule in one pass. One unparseable row must not stop the
        // others - which is what an exception would do, every minute, for as long as the row
        // existed.
        ScheduleService.NextOccurrence(Schedule("not a cron"), DateTimeOffset.UtcNow)
            .Should().BeNull();
    }

    [Fact]
    public void AcceptsSixFieldExpressionsForSecondPrecision()
    {
        // Only really needed by tests - one that has to wait a minute is one nobody runs - but it
        // has to work, because a schedule created with six fields must not be silently inert.
        var next = ScheduleService.NextOccurrence(
            Schedule("*/5 * * * * *"),
            new DateTimeOffset(2026, 9, 16, 10, 0, 0, TimeSpan.Zero));

        next.Should().Be(new DateTimeOffset(2026, 9, 16, 10, 0, 5, TimeSpan.Zero));
    }

    private static Schedule Schedule(string cron) => new()
    {
        TenantId = "acme",
        Name = "nightly",
        Cron = cron,
        Target = "knowledge-rag",
        Input = "reindex",
        RunAsUser = "schedule:nightly",
        RunAsRoles = "Admin",
        CreatedBy = "alice"
    };
}
