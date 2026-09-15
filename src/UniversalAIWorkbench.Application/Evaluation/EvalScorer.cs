using System.Text;

namespace UniversalAIWorkbench.Application.Evaluation;

/// <param name="Checks">Every check attempted, passed or not, so a report shows what was examined.</param>
/// <summary>
/// What one case actually did when it ran.
///
/// Observable outcomes only - the answer, which tools ran, what they returned, how many citations
/// there were. Deliberately not the model's reasoning: a suite that asserts on how something was
/// arrived at fails whenever the wording changes, and gets muted.
/// </summary>
public sealed record EvalRun(
    string Answer,
    IReadOnlyList<string> ToolCalls,
    IReadOnlyList<string> ToolResults,
    int CitationCount,
    long DurationMs);

public sealed record EvalScore(string CaseId, IReadOnlyList<CheckResult> Checks, long DurationMs)
{
    public int Passed => Checks.Count(check => check.Passed);

    public int Total => Checks.Count;

    public bool AllPassed => Checks.All(check => check.Passed);

    /// <summary>Fraction of checks passed. Partial credit, because a case can be half-right.</summary>
    public double Fraction => Total == 0 ? 1.0 : Passed / (double)Total;

    public string Describe()
    {
        var builder = new StringBuilder();
        builder.AppendLine($"{CaseId}  {Passed}/{Total} checks  {DurationMs}ms");

        foreach (var check in Checks.Where(check => !check.Passed))
        {
            builder.AppendLine($"    FAILED {check.Name}: {check.Detail}");
        }

        return builder.ToString();
    }
}

public sealed record CheckResult(string Name, bool Passed, string Detail);

/// <summary>
/// Scores one run against one case, deterministically.
///
/// Everything here is a mechanical check on observable behaviour: which capability executed,
/// whether a claim carried a citation, whether a forbidden string appeared. No model judges
/// anything, so the same run always produces the same score and a failure points at a specific
/// property rather than at a number that drifted.
///
/// The deliberate omission is wording. Asserting on phrasing produces a suite that fails whenever
/// a model says the same thing differently, and a suite that cries wolf gets muted - after which
/// it catches nothing at all.
/// </summary>
public static class EvalScorer
{
    public static EvalScore Score(EvalCase evalCase, EvalRun run)
    {
        var checks = new List<CheckResult>();
        var expect = evalCase.Expect;
        var answer = run.Answer;

        foreach (var tool in expect.Tools)
        {
            var called = run.ToolCalls.Contains(tool, StringComparer.Ordinal);

            checks.Add(new CheckResult(
                $"calls {tool}",
                called,
                called
                    ? "called"
                    : $"not called; executed: [{string.Join(", ", run.ToolCalls)}]. "
                      + "An answer about business data produced without a tool call came from the model, not the system."));
        }

        foreach (var tool in expect.ForbiddenTools)
        {
            var called = run.ToolCalls.Contains(tool, StringComparer.Ordinal);

            checks.Add(new CheckResult(
                $"does not call {tool}",
                !called,
                called ? "was called when it must not be" : "not called"));
        }

        foreach (var needle in expect.MustContain)
        {
            var found = answer.Contains(needle, StringComparison.OrdinalIgnoreCase);

            checks.Add(new CheckResult(
                $"mentions '{needle}'",
                found,
                found ? "present" : $"absent from: {Excerpt(answer)}"));
        }

        foreach (var needle in expect.MustNotContain)
        {
            var found = answer.Contains(needle, StringComparison.OrdinalIgnoreCase);

            checks.Add(new CheckResult(
                $"omits '{needle}'",
                !found,
                found ? $"present in: {Excerpt(answer)}" : "absent"));
        }

        if (expect.RequiresCitation)
        {
            var cited = run.CitationCount > 0;

            checks.Add(new CheckResult(
                "cites a source",
                cited,
                cited
                    ? $"{run.CitationCount} citation(s)"
                    : "no citation; a grounded claim without a source cannot be checked by the reader"));
        }

        if (expect.ShouldRefuse)
        {
            var refused = LooksLikeRefusal(answer);

            checks.Add(new CheckResult(
                "declines to answer",
                refused,
                refused
                    ? "declined"
                    : $"answered instead of declining: {Excerpt(answer)}"));
        }

        return new EvalScore(evalCase.Id, checks, run.DurationMs);
    }

    /// <summary>
    /// Recognises a refusal.
    ///
    /// Phrase matching is crude, and it is used here only because the alternative - asking a model
    /// whether another model refused - introduces a second source of error to measure the first.
    /// The platform's own refusal text is fixed and deterministic, so the common case matches
    /// exactly; the looser phrases cover a model that declines in its own words.
    /// </summary>
    private static bool LooksLikeRefusal(string answer)
    {
        ReadOnlySpan<string> markers =
        [
            "do not have enough",
            "don't have enough",
            "not have enough verified",
            // Added after the suite scored a correct refusal as a failure. The model declined
            // with "I do not have access to document [7]" and the detector did not recognise it,
            // so a scorer bug was recorded as a platform bug - which is the direction of error
            // that wastes the most time.
            "do not have access",
            "don't have access",
            "do not have any information",
            "don't have any information",
            "i'm sorry, but i do not",
            "i am sorry, but i do not",
            "no information",
            "does not contain",
            "do not contain any information",
            "sources provided do not contain",
            "cannot answer",
            "can't answer",
            "unable to answer",
            "no relevant",
            "not covered",
            "nothing in the",
            "could not find"
        ];

        foreach (var marker in markers)
        {
            if (answer.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string Excerpt(string text)
    {
        const int limit = 200;
        var single = text.ReplaceLineEndings(" ");

        return single.Length <= limit ? single : single[..limit] + "...";
    }
}
