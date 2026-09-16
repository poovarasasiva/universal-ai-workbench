using System.Text.Json;
using FluentAssertions;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Capabilities.Business;
using UniversalAIWorkbench.Application.Planning;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Agents;

/// <summary>
/// Asking a person instead of guessing.
///
/// The failure this replaces is silent: a model that cannot tell which of three orders somebody
/// meant picks one, and says so with the same fluency it uses when it is right. The wrongness
/// arrives later, as a cancelled order, not as an error.
/// </summary>
public class ClarificationTests
{
    [Fact]
    public async Task RecordsTheQuestionForTheRunItIsIn()
    {
        var collector = AmbientClarification.Begin();

        var result = await Ask("Which order did you mean - ORD-1005 or ORD-1007?", "Two orders match.");

        result.IsSuccess.Should().BeTrue();
        collector.Asked.Should().BeTrue();
        collector.Request!.Question.Should().Contain("ORD-1005");

        AmbientClarification.Clear();
    }

    [Fact]
    public async Task TellsTheModelNotToAnswerItsOwnQuestion()
    {
        // The summary goes back into the model's context. Anything resembling "the user said..."
        // would invite it to continue from an answer that does not exist yet, which is the exact
        // fabrication this tool exists to prevent.
        AmbientClarification.Begin();

        var result = await Ask("Which order?", "Ambiguous.");

        result.Value.Summary.Should().Contain("Do not answer it yourself");
        result.Value.Summary.Should().NotContain("the user said");

        AmbientClarification.Clear();
    }

    [Fact]
    public async Task RefusesOutsideARunRatherThanSwallowingTheQuestion()
    {
        // Nothing outside a run can be suspended, and nobody is listening. Accepting the call
        // would leave the model waiting for an answer that was never going to come.
        AmbientClarification.Clear();

        var result = await Ask("Which order?", "Ambiguous.");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("ask_user.not_in_a_run");
    }

    [Fact]
    public async Task KeepsTheFirstQuestionWhenAskedTwice()
    {
        // One question per run. The first is the one the model raised before it knew it would be
        // interrupted; a second would either overwrite it or turn the pause into a form for the
        // person to fill in on the agent's behalf.
        var collector = AmbientClarification.Begin();

        await Ask("Which order did you mean?", "Two match.");
        await Ask("And should I also refund it?", "Not stated.");

        collector.Request!.Question.Should().Be("Which order did you mean?");

        AmbientClarification.Clear();
    }

    [Fact]
    public void AQuestionStopsThePlanRatherThanFailingAStep()
    {
        // Treated the same way a budget ceiling is. If the executor read this as an ordinary step
        // failure it would replan around it - dropping the question and guessing, which is where
        // this started.
        PlanErrors.StopsTheRun(PlanErrors.NeedsClarification).Should().BeTrue();
        PlanErrors.StopsTheRun(PlanErrors.BudgetExhausted).Should().BeTrue();

        PlanErrors.StopsTheRun("order.not_found").Should().BeFalse();
        PlanErrors.StopsTheRun(null).Should().BeFalse();
    }

    [Fact]
    public void TheToolIsNotExposedOverMcp()
    {
        // A question only means something inside a run that can be suspended and resumed. An
        // external client calling it would be promised a pause that nothing would ever honour.
        new AskUserCapability().Descriptor.ExposeViaMcp.Should().BeFalse();
    }

    [Fact]
    public void AskingIsARead()
    {
        // Nothing changes as a result. What it does is stop the run, which is strictly safer than
        // continuing - so the worst case of over-use is an annoyed person, not a wrong action.
        var descriptor = new AskUserCapability().Descriptor;

        descriptor.Risk.Should().Be(RiskLevel.Read);
        descriptor.RequiredPermission.Should().Be(Permissions.WorkflowExecute);
    }

    private static Task<Domain.Common.Result<UniversalAIWorkbench.Application.Capabilities.CapabilityOutput>> Ask(
        string question, string why) =>
        new AskUserCapability().ExecuteAsync(
            JsonSerializer.Deserialize<JsonElement>(
                JsonSerializer.Serialize(new { question, why })),
            new CallerContext
            {
                TenantId = "acme",
                UserId = "alice",
                CorrelationId = "test",
                Permissions = new HashSet<string>(StringComparer.Ordinal) { Permissions.WorkflowExecute }
            },
            CancellationToken.None);
}
