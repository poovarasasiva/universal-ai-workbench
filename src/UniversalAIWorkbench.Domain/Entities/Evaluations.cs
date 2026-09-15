namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// One execution of a dataset, and what it was measured against.
///
/// The problem it solves: a score was a number printed by a test run and then lost. "Is this prompt
/// better than the one we had?" could only be answered by remembering, and comparing two changes
/// meant comparing two people's recollections of two console outputs.
///
/// **A score without its conditions is not a measurement.** The agent, the exact instructions it
/// ran (by hash), the model behind each role and the embedding version all travel with the numbers,
/// because changing any of them makes the numbers mean something else. That is the same reasoning
/// the JSONL baseline already used for its <c>measuredWith</c> block - this puts it somewhere two
/// runs can be compared programmatically.
///
/// The datasets stay in Git as JSONL. They are reviewed like code, and a golden case that could be
/// edited through an API is a golden case that quietly stops being golden.
/// </summary>
public sealed class EvaluationRun : TenantEntity
{
    /// <summary>Which dataset was run, by file name - "rag", "tool-calling", "security".</summary>
    public required string Dataset { get; set; }

    /// <summary>
    /// What was being evaluated: an agent name, or a workflow name.
    ///
    /// Free text rather than a foreign key, because an agent can be deleted from configuration and
    /// the run that measured it is still a fact about what happened.
    /// </summary>
    public required string Subject { get; set; }

    /// <summary>The subject's version at the time, as its definition declared it.</summary>
    public string? SubjectVersion { get; set; }

    /// <summary>
    /// SHA-256 of the rendered instructions, when the subject was an agent.
    ///
    /// The field that makes a comparison trustworthy. A version is written by hand and a
    /// configuration edit does not move it, so two runs can claim the same version and have been
    /// measuring different prompts - which is precisely the case somebody runs an evaluation to
    /// settle.
    /// </summary>
    public string? PromptHash { get; set; }

    /// <summary>Model ids per role, as JSON. Identifiers, never payloads.</summary>
    public string? Models { get; set; }

    public string? EmbeddingVersion { get; set; }

    /// <summary>Who or what started it - a user id, or the scheduler.</summary>
    public required string StartedBy { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public int CaseCount { get; set; }

    /// <summary>
    /// Cases where every check passed.
    ///
    /// Kept alongside the fractional score because they answer different questions: a suite can
    /// improve its average while breaking a case that used to pass completely, and only one of
    /// those numbers shows it.
    /// </summary>
    public int CasesFullyPassed { get; set; }

    /// <summary>Mean fraction of checks passed across cases, in [0,1].</summary>
    public double Score { get; set; }

    public long DurationMs { get; set; }

    public List<EvaluationResult> Results { get; set; } = [];
}

/// <summary>
/// How one case went in one run.
///
/// Holds the checks and their verdicts, never the model's answer. An evaluation result is evidence
/// about behaviour, and storing every answer would turn a results table into a second, permanent
/// copy of everything the platform has ever said - with different retention from the trace store
/// that deliberately expires.
/// </summary>
public sealed class EvaluationResult
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid EvaluationRunId { get; set; }

    public required string CaseId { get; set; }

    public int ChecksPassed { get; set; }

    public int ChecksTotal { get; set; }

    /// <summary>Fraction of checks passed, so a partly-right case is not simply a failure.</summary>
    public double Fraction { get; set; }

    /// <summary>
    /// Which checks failed and why, as JSON.
    ///
    /// The part somebody actually reads when a comparison goes red. Bounded by the number of checks
    /// a case declares, so it cannot grow with the size of an answer.
    /// </summary>
    public string? Failures { get; set; }

    /// <summary>
    /// An advisory judge's score, when one ran.
    ///
    /// Null when no judge model is configured, which is the default. **Never part of pass or fail** -
    /// it is recorded next to the deterministic verdict, not folded into it. A gate that can be
    /// talked out of its conclusion is not a gate.
    /// </summary>
    public double? JudgeScore { get; set; }

    public long DurationMs { get; set; }
}

/// <summary>
/// What somebody thought of an answer.
///
/// Separate from evaluation because it is the opposite direction: an evaluation asks whether the
/// platform met a standard somebody wrote down in advance, and this is somebody telling us the
/// standard was wrong or missing. Promoting one into a dataset case is a deliberate review step,
/// not an automatic one - feedback is a signal, and a golden case is a commitment.
/// </summary>
public sealed class RunFeedback : TenantEntity
{
    public Guid WorkflowExecutionId { get; set; }

    public required string UserId { get; set; }

    /// <summary>True for helpful, false for not. Deliberately binary - a five-point scale invites
    /// a middle nobody can act on.</summary>
    public bool Helpful { get; set; }

    /// <summary>
    /// Why, in the user's words. Optional, and the most useful field here when present.
    /// </summary>
    public string? Reason { get; set; }

    /// <summary>
    /// Set when an administrator has turned this into a dataset case.
    ///
    /// Recorded so the same complaint is not promoted twice, and so a case in a dataset can be
    /// traced back to the run that prompted it.
    /// </summary>
    public bool Promoted { get; set; }
}
