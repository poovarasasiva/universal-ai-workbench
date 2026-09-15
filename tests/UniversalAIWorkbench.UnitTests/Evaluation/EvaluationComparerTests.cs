using FluentAssertions;
using UniversalAIWorkbench.Application.Evaluation;
using UniversalAIWorkbench.Domain.Entities;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Evaluation;

/// <summary>
/// Comparing two evaluation runs.
///
/// The question this answers is "is this prompt better than the one we had", and the ways of getting
/// it wrong are all about comparing things that are not comparable. So the warnings matter as much
/// as the numbers - and they are warnings rather than refusals, because comparing across a model
/// change is sometimes exactly what somebody wants. Doing it without noticing is the failure.
/// </summary>
public class EvaluationComparerTests
{
    [Fact]
    public void ARegressionIsReportedWorstFirst()
    {
        // A comparison is read to find what broke. Burying the biggest regression under a list of
        // small ones is how a report gets skimmed.
        var comparison = Compare(
            [("a", 1.0), ("b", 1.0), ("c", 1.0)],
            [("a", 0.9), ("b", 0.2), ("c", 1.0)]);

        comparison.Regressions.Select(r => r.CaseId).Should().Equal("b", "a");
        comparison.Regressions[0].Change.Should().BeApproximately(-0.8, 0.001);
    }

    [Fact]
    public void ImprovementsAreReportedSeparately()
    {
        var comparison = EvaluationComparer.Compare(
            Summary("rag", "data", promptHash: "before", score: 0.5), Results([("a", 0.5)]),
            Summary("rag", "data", promptHash: "after", score: 1.0), Results([("a", 1.0)]));

        comparison.Improvements.Should().ContainSingle();
        comparison.Regressions.Should().BeEmpty();
        comparison.ScoreChange.Should().BeApproximately(0.5, 0.001);
    }

    [Fact]
    public void TinyMovementsAreNotReportedAsChanges()
    {
        // Without a noise band every comparison reports dozens of small movements and the real
        // regression is lost among them - the same reason the JSONL baseline sets its thresholds
        // below what was measured rather than at it.
        var comparison = Compare([("a", 0.900)], [("a", 0.895)]);

        comparison.Regressions.Should().BeEmpty();
        comparison.Improvements.Should().BeEmpty();
    }

    [Fact]
    public void TheSamePromptHashOnBothSidesIsWarnedAbout()
    {
        // The interesting null result. Somebody expecting a prompt change to show up needs to know
        // the prompt did not actually change, rather than concluding the change had no effect.
        var comparison = EvaluationComparer.Compare(
            Summary("rag", "data", promptHash: "abc123"), Results([("a", 1.0)]),
            Summary("rag", "data", promptHash: "abc123"), Results([("a", 0.5)]));

        comparison.Warnings.Should().ContainSingle(warning => warning.Contains("same prompt hash"));
    }

    [Fact]
    public void DifferentDatasetsAreWarnedAboutRatherThanRefused()
    {
        var comparison = EvaluationComparer.Compare(
            Summary("rag", "data"), Results([("a", 1.0)]),
            Summary("tool-calling", "data"), Results([("a", 1.0)]));

        comparison.Warnings.Should().Contain(warning => warning.Contains("different datasets"));
    }

    [Fact]
    public void DifferentSubjectsAreWarnedAbout()
    {
        var comparison = EvaluationComparer.Compare(
            Summary("rag", "data"), Results([("a", 1.0)]),
            Summary("rag", "order-investigator"), Results([("a", 1.0)]));

        comparison.Warnings.Should().Contain(warning => warning.Contains("different subjects"));
    }

    [Fact]
    public void ACaseThatDisappearedIsWarnedAbout()
    {
        // A case removed from a dataset makes the average move for a reason that has nothing to do
        // with the change being measured - which reads as an improvement if nobody says so.
        var comparison = Compare([("a", 1.0), ("removed", 0.0)], [("a", 1.0)]);

        comparison.Warnings.Should().Contain(warning => warning.Contains("not in the later one"));
    }

    [Fact]
    public void ANewCaseCountsAsAnImprovementFromNothing()
    {
        // Treated as 0 before rather than excluded. A case added and passing is a real gain in what
        // the suite covers, and hiding it would understate the change.
        var comparison = Compare([("a", 1.0)], [("a", 1.0), ("new", 1.0)]);

        comparison.Improvements.Should().ContainSingle(c => c.CaseId == "new");
        comparison.Improvements[0].Before.Should().BeNull();
    }

    [Fact]
    public void ComparableRunsProduceNoWarnings()
    {
        var comparison = EvaluationComparer.Compare(
            Summary("rag", "data", promptHash: "before"), Results([("a", 0.5)]),
            Summary("rag", "data", promptHash: "after"), Results([("a", 1.0)]));

        comparison.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AnIncompleteRunIsWarnedAbout()
    {
        // Its score is zero because the score is computed when a run finishes. Compared against a
        // finished run, that reports a change the size of the other run's score and attributes it
        // to whatever was being tested.
        var incomplete = new EvaluationSummary(
            Guid.CreateVersion7(), "rag", "data", "v1", "abc", 0, 0, 0,
            DateTimeOffset.UtcNow, CompletedAt: null);

        var comparison = EvaluationComparer.Compare(
            incomplete, Results([]),
            Summary("rag", "data", promptHash: "def", score: 0.9), Results([("a", 0.9)]));

        comparison.Warnings.Should().Contain(warning => warning.Contains("never completed"));
    }

    private static EvaluationComparison Compare(
        (string Id, double Fraction)[] before, (string Id, double Fraction)[] after) =>
        EvaluationComparer.Compare(
            Summary("rag", "data", promptHash: "before"), Results(before),
            Summary("rag", "data", promptHash: "after"), Results(after));

    /// <param name="score">
    /// The run's stored score. It is what the headline change is computed from, so a test that
    /// leaves it at zero is not testing the headline at all - which is how this helper was wrong
    /// the first time.
    /// </param>
    private static EvaluationSummary Summary(
        string dataset, string subject, string? promptHash = null, double score = 0) =>
        new(Guid.CreateVersion7(), dataset, subject, "v1", promptHash, 0, 0, score,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static List<EvaluationResult> Results((string Id, double Fraction)[] cases) =>
        cases.Select(item => new EvaluationResult
        {
            CaseId = item.Id,
            Fraction = item.Fraction,
            ChecksTotal = 1,
            ChecksPassed = item.Fraction >= 1 ? 1 : 0
        }).ToList();
}
