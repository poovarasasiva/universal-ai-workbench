using System.Text.Json;
using FluentAssertions;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Capabilities.Business;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Capabilities;

/// <summary>
/// Pins the lookback window to calendar days.
///
/// This exists because of a defect found by running a real investigation. A user asked why a
/// customer had authentication failures "yesterday"; the model passed <c>withinDays: 1</c>, which
/// was a rolling 24-hour window; the incident had happened 33 hours earlier - yesterday by the
/// calendar, outside the window by the clock. The search returned nothing and the investigation
/// concluded there had been no incident.
///
/// That is the worst shape of bug: it produced a confident, well-formed, wrong answer, and looked
/// exactly like an absence of data.
/// </summary>
public class SearchIncidentsWindowTests
{
    private static readonly CallerContext Caller = new()
    {
        TenantId = "acme",
        UserId = "alice",
        CorrelationId = "corr-1",
        Permissions = new HashSet<string>(StringComparer.Ordinal) { Permissions.IncidentRead }
    };

    [Theory]
    [InlineData(0, 1)]    // just after midnight yesterday
    [InlineData(10, 18)]  // mid-morning yesterday - the timestamp from the original failure
    [InlineData(23, 59)]  // just before midnight yesterday
    public async Task WithinOneDay_IncludesAnIncidentAtAnyHourOfYesterday(int hour, int minute)
    {
        // The case that failed, expressed so it does not depend on what time the test runs.
        //
        // The original assertion said "33 hours ago", which is only yesterday if you ask in the
        // evening; at 06:00 it is two days back. A test whose premise shifts with the clock is
        // worse than no test, because it fails for a reason unrelated to the behaviour.
        var store = new RecordingIncidentStore();

        await new SearchIncidents(store).ExecuteAsync(
            Arguments(withinDays: 1), Caller, CancellationToken.None);

        var yesterday = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero)
            .AddDays(-1)
            .AddHours(hour)
            .AddMinutes(minute);

        store.Since.Should().BeOnOrBefore(yesterday);
    }

    [Fact]
    public async Task WithinOneDay_StartsAtMidnightYesterday()
    {
        var store = new RecordingIncidentStore();

        await new SearchIncidents(store).ExecuteAsync(
            Arguments(withinDays: 1), Caller, CancellationToken.None);

        var expected = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).AddDays(-1);
        store.Since.Should().Be(expected);
    }

    [Fact]
    public async Task TheWindowAlwaysStartsAtAMidnightBoundary()
    {
        // A boundary that moves with the clock is what produced the original bug, so the window
        // must not depend on what time of day the question is asked.
        var store = new RecordingIncidentStore();

        await new SearchIncidents(store).ExecuteAsync(
            Arguments(withinDays: 7), Caller, CancellationToken.None);

        store.Since!.Value.TimeOfDay.Should().Be(TimeSpan.Zero);
        store.Since.Value.Offset.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task LargerWindowsReachProportionallyFurtherBack()
    {
        var oneDay = new RecordingIncidentStore();
        var thirtyDays = new RecordingIncidentStore();

        await new SearchIncidents(oneDay).ExecuteAsync(
            Arguments(withinDays: 1), Caller, CancellationToken.None);
        await new SearchIncidents(thirtyDays).ExecuteAsync(
            Arguments(withinDays: 30), Caller, CancellationToken.None);

        (oneDay.Since!.Value - thirtyDays.Since!.Value).Should().Be(TimeSpan.FromDays(29));
    }

    [Fact]
    public async Task AnOutOfRangeWindowIsRefusedBeforeTheHandlerRuns()
    {
        // Schema validation rejects it, so the handler is never reached and the store is never
        // touched. The Math.Clamp inside the handler is therefore defence in depth for a value
        // that already passed validation, not the primary control - which is worth knowing, since
        // the obvious assumption is the opposite.
        var store = new RecordingIncidentStore();

        var result = await new SearchIncidents(store).ExecuteAsync(
            Arguments(withinDays: 100_000), Caller, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(UniversalAIWorkbench.Domain.Common.ErrorKind.Validation);
        store.Since.Should().BeNull(because: "an unbounded scan must not reach the data layer");
    }

    [Fact]
    public async Task AnEmptyResultIsReportedAsAFinding_NotAsAFailure()
    {
        // "No incidents in this window" is a genuine and useful answer during an investigation.
        var result = await new SearchIncidents(new RecordingIncidentStore())
            .ExecuteAsync(Arguments(withinDays: 1), Caller, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Summary.Should().Contain("No incidents found since");
    }

    private static JsonElement Arguments(int withinDays) =>
        JsonSerializer.Deserialize<JsonElement>($"{{\"withinDays\":{withinDays}}}");

    private sealed class RecordingIncidentStore : IIncidentReadStore
    {
        public DateTimeOffset? Since { get; private set; }

        public Task<IReadOnlyList<IncidentView>> SearchAsync(
            string tenantId,
            string? customerCode,
            string? customerName,
            string? component,
            DateTimeOffset? since,
            int limit,
            CancellationToken cancellationToken)
        {
            Since = since;
            return Task.FromResult<IReadOnlyList<IncidentView>>([]);
        }
    }
}
