namespace UniversalAIWorkbench.Application.Agents;

/// <summary>What an evaluator concluded about an answer.</summary>
/// <param name="Passed">False means the answer should not be returned as it stands.</param>
/// <param name="Reason">Why, in terms a person or a replanning prompt can act on.</param>
public sealed record EvaluationVerdict(bool Passed, string? Reason = null)
{
    public static EvaluationVerdict Pass() => new(true);

    public static EvaluationVerdict Fail(string reason) => new(false, reason);
}

/// <summary>
/// A check on an agent's answer, run before it is returned.
///
/// Deterministic implementations run first and decide the outcome; a model-based critic may run
/// after them, and only when one is configured. That order is deliberate and is the same reasoning
/// that keeps an LLM judge out of the CI gate: a check that can be talked out of its conclusion is
/// not a gate, and running it first would let it overrule one that cannot.
///
/// An evaluator says whether an answer is acceptable. It never edits one. An evaluator that could
/// rewrite the answer would be a second author with none of the first one's evidence.
/// </summary>
public interface IAgentEvaluator
{
    /// <summary>Name an agent definition refers to. Stable; it appears in configuration.</summary>
    string Name { get; }

    /// <summary>
    /// True when this check is deterministic - the same input always yields the same verdict.
    ///
    /// Determines ordering. Deterministic checks run first and short-circuit, so a model call is
    /// only spent on an answer that already passed everything cheaper and surer.
    /// </summary>
    bool IsDeterministic => true;

    Task<EvaluationVerdict> EvaluateAsync(
        AgentAnswer answer, CancellationToken cancellationToken);
}

/// <summary>What an agent produced, and what it is claimed to rest on.</summary>
/// <param name="Goal">What was asked.</param>
/// <param name="Text">The answer itself.</param>
/// <param name="Evidence">
/// What the run established along the way - step results, retrieved passages. Evaluators that check
/// grounding compare the answer against this rather than against the world.
/// </param>
public sealed record AgentAnswer(
    string Goal, string Text, IReadOnlyList<string> Evidence);

/// <summary>
/// Refuses an answer that says nothing.
///
/// The failure it catches is specific and has happened repeatedly on small models: the run works,
/// every step succeeds, and the final composition comes back empty or as a single word. Returned as
/// an answer it looks like a very short one; caught here it is what it is - a dependency failure.
/// </summary>
public sealed class NonEmptyAnswerEvaluator : IAgentEvaluator
{
    public string Name => "non-empty";

    public Task<EvaluationVerdict> EvaluateAsync(
        AgentAnswer answer, CancellationToken cancellationToken) =>
        Task.FromResult(answer.Text.Trim().Length >= 2
            ? EvaluationVerdict.Pass()
            : EvaluationVerdict.Fail("The agent produced no usable answer."));
}

/// <summary>
/// Refuses an answer that asserts things the run never established.
///
/// A deliberately weak check, and the weakness is the point. It does not try to decide whether the
/// answer is true - nothing deterministic can - only whether an answer that cites nothing was
/// produced by a run that found nothing. An agent that gathered no evidence and still answered
/// confidently is the shape of a fabrication, whatever the words are.
///
/// It stays quiet when evidence exists, because judging whether an answer follows from its evidence
/// is exactly the job a deterministic check cannot do and a critic can.
/// </summary>
public sealed class GroundedAnswerEvaluator : IAgentEvaluator
{
    public string Name => "grounded";

    public Task<EvaluationVerdict> EvaluateAsync(
        AgentAnswer answer, CancellationToken cancellationToken)
    {
        if (answer.Evidence.Count > 0)
        {
            return Task.FromResult(EvaluationVerdict.Pass());
        }

        // No evidence at all. An answer that admits it found nothing is correct; one that asserts
        // a fact is not, and the difference is visible in the words.
        var admits = Disclaimers.Any(phrase =>
            answer.Text.Contains(phrase, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(admits
            ? EvaluationVerdict.Pass()
            : EvaluationVerdict.Fail(
                "The run established no evidence, but the answer states facts as though it had. "
                + "Say what could not be determined instead."));
    }

    /// <summary>
    /// Ways of saying "I could not establish this".
    ///
    /// A list rather than a model call, because this runs on every answer and the cost of a model
    /// call here would be paid constantly to decide something a phrase match decides well enough.
    /// It errs towards passing: a false failure would refuse a good answer, which is worse than
    /// letting a rare fabrication through to the critic.
    /// </summary>
    private static readonly string[] Disclaimers =
    [
        "could not", "couldn't", "unable to", "no information", "not found", "nothing was found",
        "no evidence", "undetermined", "cannot determine", "can't determine", "do not have",
        "don't have", "not available", "no record", "unavailable"
    ];
}
