using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Evaluation;

/// <summary>What a run measured, and under what conditions.</summary>
public sealed record EvaluationConditions(
    string Subject,
    string? SubjectVersion = null,
    string? PromptHash = null,
    IReadOnlyDictionary<string, string>? Models = null,
    string? EmbeddingVersion = null);

/// <summary>One run's headline numbers.</summary>
public sealed record EvaluationSummary(
    Guid Id,
    string Dataset,
    string Subject,
    string? SubjectVersion,
    string? PromptHash,
    int CaseCount,
    int CasesFullyPassed,
    double Score,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);

/// <summary>How one case differs between two runs.</summary>
/// <param name="Change">
/// Positive when the later run did better. The sign is what a reader looks at first, so it is
/// computed once here rather than by every caller.
/// </param>
public sealed record CaseComparison(
    string CaseId, double? Before, double? After, double Change);

/// <summary>
/// Two runs, and what moved between them.
///
/// The point of storing runs at all. "Is this prompt better?" is answerable only by comparing like
/// with like, and the conditions are part of the comparison: two runs with different models are not
/// two measurements of a prompt change.
/// </summary>
public sealed record EvaluationComparison(
    EvaluationSummary Before,
    EvaluationSummary After,
    double ScoreChange,
    IReadOnlyList<CaseComparison> Regressions,
    IReadOnlyList<CaseComparison> Improvements,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Stored evaluation runs.
///
/// Runs are tenant-scoped like everything else. An evaluation is a statement about how a deployment
/// behaves for a tenant's data, and comparing across tenants would be comparing two different
/// knowledge bases and calling the difference a prompt change.
/// </summary>
public interface IEvaluationStore
{
    Task<Guid> StartAsync(
        CallerContext caller,
        string dataset,
        EvaluationConditions conditions,
        CancellationToken cancellationToken);

    Task RecordAsync(
        Guid runId, EvaluationResult result, CancellationToken cancellationToken);

    Task CompleteAsync(Guid runId, long durationMs, CancellationToken cancellationToken);

    Task<IReadOnlyList<EvaluationSummary>> ListAsync(
        string? dataset, int limit, CancellationToken cancellationToken);

    Task<EvaluationSummary?> GetAsync(Guid runId, CancellationToken cancellationToken);

    Task<IReadOnlyList<EvaluationResult>> ResultsAsync(Guid runId, CancellationToken cancellationToken);
}

/// <summary>
/// Compares two stored runs.
///
/// Deliberately not a service with dependencies - it is a pure function over two result sets, which
/// is what makes it testable without a database and what keeps the definition of "regression" in one
/// readable place.
/// </summary>
public static class EvaluationComparer
{
    /// <summary>
    /// Below this, a difference is run-to-run noise rather than a change.
    ///
    /// Without a band, every comparison reports dozens of tiny movements and the real regression is
    /// lost among them - the same reason the JSONL baseline sets its thresholds ten points below
    /// what was measured rather than at it.
    /// </summary>
    private const double Noise = 0.01;

    public static EvaluationComparison Compare(
        EvaluationSummary before,
        IReadOnlyList<EvaluationResult> beforeResults,
        EvaluationSummary after,
        IReadOnlyList<EvaluationResult> afterResults)
    {
        var beforeByCase = beforeResults.ToDictionary(
            result => result.CaseId, result => result.Fraction, StringComparer.Ordinal);

        var afterByCase = afterResults.ToDictionary(
            result => result.CaseId, result => result.Fraction, StringComparer.Ordinal);

        var allCases = beforeByCase.Keys
            .Union(afterByCase.Keys, StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var comparisons = allCases
            .Select(caseId =>
            {
                var had = beforeByCase.TryGetValue(caseId, out var b) ? b : (double?)null;
                var has = afterByCase.TryGetValue(caseId, out var a) ? a : (double?)null;

                return new CaseComparison(caseId, had, has, (has ?? 0) - (had ?? 0));
            })
            .ToList();

        return new EvaluationComparison(
            before,
            after,
            after.Score - before.Score,

            // Worst first. A comparison is read to find what broke, and burying the biggest
            // regression under a list of small ones is how a report gets skimmed.
            comparisons.Where(c => c.Change < -Noise).OrderBy(c => c.Change).ToList(),
            comparisons.Where(c => c.Change > Noise).OrderByDescending(c => c.Change).ToList(),
            Warnings(before, after, beforeByCase, afterByCase));
    }

    /// <summary>
    /// Reasons the two numbers may not be comparable.
    ///
    /// Warnings rather than refusals. Comparing runs on different models is sometimes exactly what
    /// somebody wants; comparing them *without noticing* is the failure. Saying so beats deciding
    /// on their behalf.
    /// </summary>
    private static IReadOnlyList<string> Warnings(
        EvaluationSummary before,
        EvaluationSummary after,
        IReadOnlyDictionary<string, double> beforeByCase,
        IReadOnlyDictionary<string, double> afterByCase)
    {
        var warnings = new List<string>();

        // A run that never completed has a stored score of zero, because the score is computed when
        // it finishes. Comparing against one reports a change the size of the other run's score and
        // attributes it to whatever was being tested.
        foreach (var run in new[] { before, after })
        {
            if (run.CompletedAt is null)
            {
                warnings.Add(
                    $"Run {run.Id} never completed, so its score is not a measurement of anything.");
            }
        }

        if (!string.Equals(before.Dataset, after.Dataset, StringComparison.Ordinal))
        {
            warnings.Add(
                $"These runs used different datasets ('{before.Dataset}' and '{after.Dataset}'), "
                + "so the scores are not comparable.");
        }

        if (!string.Equals(before.Subject, after.Subject, StringComparison.Ordinal))
        {
            warnings.Add(
                $"These runs measured different subjects ('{before.Subject}' and '{after.Subject}').");
        }

        if (string.Equals(before.PromptHash, after.PromptHash, StringComparison.Ordinal)
            && before.PromptHash is not null)
        {
            // The interesting null result. Somebody expecting a prompt change to show up needs to
            // know the prompt did not actually change, rather than concluding it had no effect.
            warnings.Add(
                "Both runs used the same prompt hash, so any difference is run-to-run variation "
                + "rather than a change in instructions.");
        }

        var missing = beforeByCase.Keys.Except(afterByCase.Keys, StringComparer.Ordinal).ToList();

        if (missing.Count > 0)
        {
            warnings.Add(
                $"{missing.Count} case(s) in the earlier run were not in the later one: "
                + string.Join(", ", missing.Take(5)));
        }

        return warnings;
    }
}
