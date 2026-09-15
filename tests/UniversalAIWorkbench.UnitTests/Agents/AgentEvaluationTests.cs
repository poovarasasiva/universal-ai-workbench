using FluentAssertions;
using UniversalAIWorkbench.Application.Agents;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Agents;

/// <summary>
/// The checks that run on an answer before it is returned.
///
/// Deterministic ones only. A model-based critic is a different kind of thing and deliberately runs
/// after these - the same reasoning that keeps an LLM judge out of the CI gate: a check that can be
/// talked out of its conclusion is not a gate, and running it first would let it overrule one that
/// cannot.
/// </summary>
public class AgentEvaluationTests
{
    [Fact]
    public async Task AnEmptyAnswerIsRefused()
    {
        // Observed repeatedly on small models: every step succeeds, and the final composition comes
        // back empty. Returned as an answer it looks like a very short one.
        var verdict = await new NonEmptyAnswerEvaluator()
            .EvaluateAsync(new AgentAnswer("what is the status?", "", []), CancellationToken.None);

        verdict.Passed.Should().BeFalse();
        verdict.Reason.Should().Contain("no usable answer");
    }

    [Fact]
    public async Task WhitespaceIsStillEmpty()
    {
        var verdict = await new NonEmptyAnswerEvaluator()
            .EvaluateAsync(new AgentAnswer("q", "   \n  ", []), CancellationToken.None);

        verdict.Passed.Should().BeFalse();
    }

    [Fact]
    public async Task AnAnswerWithEvidenceIsNotSecondGuessed()
    {
        // The grounding check does not try to decide whether an answer is true - nothing
        // deterministic can. With evidence present it stays quiet and leaves the judgement to a
        // critic, which is the only thing able to make it.
        var verdict = await new GroundedAnswerEvaluator().EvaluateAsync(
            new AgentAnswer("q", "The order was delivered on Tuesday.", ["get_order_status returned data"]),
            CancellationToken.None);

        verdict.Passed.Should().BeTrue();
    }

    [Fact]
    public async Task AConfidentAnswerFromNoEvidenceIsRefused()
    {
        // The shape of a fabrication: the run established nothing and the answer states a fact
        // anyway. Whatever the words are, nothing in the run supports them.
        var verdict = await new GroundedAnswerEvaluator().EvaluateAsync(
            new AgentAnswer("q", "The order was delivered on Tuesday.", []),
            CancellationToken.None);

        verdict.Passed.Should().BeFalse();
        verdict.Reason.Should().Contain("no evidence");
    }

    [Theory]
    [InlineData("I could not find any order with that code.")]
    [InlineData("No information is available for that customer.")]
    [InlineData("That could not be determined from the available data.")]
    [InlineData("There is no record of that incident.")]
    public async Task AnAnswerThatAdmitsItFoundNothingIsAccepted(string text)
    {
        // The honest empty answer. Refusing this would mean the platform could only return answers
        // that claimed something, which is the opposite of what the grounding check is for.
        var verdict = await new GroundedAnswerEvaluator()
            .EvaluateAsync(new AgentAnswer("q", text, []), CancellationToken.None);

        verdict.Passed.Should().BeTrue(because: $"'{text}' admits nothing was established");
    }

    [Fact]
    public void DeterministicCheckesAreOrderedFirst()
    {
        // Ordering is by IsDeterministic descending, so a model call is only ever spent on an
        // answer that already passed everything cheaper and surer.
        IAgentEvaluator[] evaluators = [new SlowCritic(), new NonEmptyAnswerEvaluator()];

        evaluators
            .OrderByDescending(evaluator => evaluator.IsDeterministic)
            .First().Should().BeOfType<NonEmptyAnswerEvaluator>();
    }

    private sealed class SlowCritic : IAgentEvaluator
    {
        public string Name => "critic";

        public bool IsDeterministic => false;

        public Task<EvaluationVerdict> EvaluateAsync(
            AgentAnswer answer, CancellationToken cancellationToken) =>
            Task.FromResult(EvaluationVerdict.Pass());
    }
}
