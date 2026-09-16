using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities.Business;

public sealed class AskUserArguments
{
    [Required]
    [Description(
        "The question, written for the person who will read it. One question, specific enough "
        + "to answer in a sentence.")]
    [StringLength(400, MinimumLength = 5)]
    public string Question { get; set; } = string.Empty;

    [Required]
    [Description("Why you cannot continue without this. Shown to the person alongside the question.")]
    [StringLength(400, MinimumLength = 3)]
    public string Why { get; set; } = string.Empty;
}

/// <summary>
/// Asks the person who started the run for something only they know.
///
/// This exists because the alternative is guessing. A model that cannot tell which of three orders
/// somebody meant will pick one, and it will do so with the same fluency it uses when it is right -
/// so the failure is silent and arrives as a cancelled order rather than as an error. Giving it a
/// way to say "I need to know X" makes not knowing an outcome the platform can act on.
///
/// **Read risk, and it genuinely is one.** Nothing changes as a result of asking. What it does is
/// stop the run, which is strictly safer than continuing - so this is the rare tool where the worst
/// case of the model over-using it is an annoyed person, not a wrong action. That asymmetry is why
/// it needs no approval and no special permission beyond running workflows at all.
///
/// It records the question rather than delivering it. Whether a run can pause, how the question
/// reaches someone, and what happens if nobody answers are decisions for the application, not for
/// the model: the agent decides what to ask, the platform decides what asking means.
///
/// Not exposed over MCP. The question only means anything inside a run that can be suspended and
/// resumed, and an external client calling it would get a promise of a pause that nothing would
/// ever honour.
/// </summary>
public sealed class AskUserCapability : Capability<AskUserArguments>
{
    public override CapabilityDescriptor Descriptor => new()
    {
        Name = "ask_user",

        Description =
            "Asks the person who made this request a question, and pauses until they answer. Use "
            + "it when you cannot continue without something only they know - which order they "
            + "meant, whether to proceed - rather than guessing. Do not use it for anything you "
            + "could look up with another tool.",

        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "question": {
                  "type": "string",
                  "description": "The question, written for a person to read."
                },
                "why": {
                  "type": "string",
                  "description": "Why you cannot continue without the answer."
                }
              },
              "required": ["question", "why"]
            }
            """),

        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.WorkflowExecute,

        // See the class summary: a question is only meaningful inside a suspendable run.
        ExposeViaMcp = false
    };

    protected override Task<Result<CapabilityOutput>> HandleAsync(
        AskUserArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        var collector = AmbientClarification.Collector;

        if (collector is null)
        {
            // Outside a run there is nothing to suspend and nobody to route the question to.
            // Saying so plainly is better than accepting the call and dropping the question, which
            // would leave the model waiting for an answer that was never going to come.
            return Task.FromResult(Result<CapabilityOutput>.Failure(Error.Validation(
                "ask_user.not_in_a_run",
                "This can only be used inside a workflow run, which can be paused for an answer. "
                + "Answer from what you already know, or say what you would need.")));
        }

        collector.Ask(new ClarificationRequest(arguments.Question.Trim(), arguments.Why.Trim()));

        return Task.FromResult(Result<CapabilityOutput>.Success(new CapabilityOutput(
            new { asked = true },

            // What the model is told. Deliberately not "the user said..." - there is no answer yet,
            // and inventing one is the exact failure this tool exists to prevent.
            $"The question has been put to the person who made this request: {arguments.Question}. "
            + "The run will stop here until they answer. Do not answer it yourself.")));
    }
}
