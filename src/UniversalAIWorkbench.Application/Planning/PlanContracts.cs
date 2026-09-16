using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Planning;

/// <summary>
/// Error codes the plan executor itself reacts to.
///
/// A step normally fails on its own and the plan carries on around it - that is what a dependency
/// graph is for. These are the failures that mean the plan should stop rather than continue, and
/// they are named constants because the alternative is the executor matching on a string somebody
/// else chose, which drifts silently the first time anyone rewords it.
/// </summary>
public static class PlanErrors
{
    /// <summary>
    /// The run has spent its budget. Every remaining step would fail the same way.
    ///
    /// Returning this rather than an ordinary failure is what stops the executor attempting each
    /// remaining step in turn - which it did, producing a step row, a journal entry and an
    /// interrupt event for every one of them, all saying the same thing.
    /// </summary>
    public const string BudgetExhausted = "agent.budget_exhausted";

    /// <summary>
    /// The agent asked the person a question and cannot continue until it is answered.
    ///
    /// Stops the plan for the same reason a budget does, and for a sharper one: an agent that
    /// asked a question and then kept going would answer it itself, which is exactly the guess the
    /// question was raised to avoid.
    /// </summary>
    public const string NeedsClarification = "agent.needs_clarification";

    /// <summary>
    /// Whether this error means "stop the run" rather than "this step failed".
    ///
    /// A set rather than a chain of comparisons, because the executor asks this in two places and
    /// the two drifted apart the first time a code was added - one of them kept walking the plan
    /// after the other had decided to stop.
    /// </summary>
    public static bool StopsTheRun(string? code) =>
        code is BudgetExhausted or NeedsClarification;
}

/// <summary>What happened to one step.</summary>
public enum PlanStepStatus
{
    Pending = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,

    /// <summary>Not attempted, because something it depended on failed.</summary>
    Skipped = 4
}

/// <summary>
/// One unit of work in a plan.
///
/// Deliberately describes intent rather than naming a capability. A planner that emitted tool calls
/// would be choosing HOW as well as WHAT, and the platform's whole shape is that the model decides
/// what it needs while code decides whether and how it happens. A step says "find the orders that
/// are still open"; the agent executing it picks the capability, and the invoker still gates it.
/// </summary>
public sealed class PlanStep
{
    [Required]
    [Description("Short identifier for this step, referenced by later steps that depend on it.")]
    [StringLength(40, MinimumLength = 1)]
    public string Id { get; set; } = string.Empty;

    [Required]
    [Description("What this step must establish or do, in one sentence.")]
    [StringLength(500, MinimumLength = 3)]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Ids of steps that must finish first.
    ///
    /// The reason a plan is a graph rather than a list: two lookups that need nothing from each
    /// other should not be serialised just because the model wrote one of them second.
    /// </summary>
    [Description("Ids of steps that must complete before this one can start. Empty if none.")]
    public IList<string> DependsOn { get; set; } = [];

    public PlanStepStatus Status { get; set; } = PlanStepStatus.Pending;

    /// <summary>What the step produced, once it has run. Fed to steps that depend on it.</summary>
    public string? Result { get; set; }

    /// <summary>Why it failed, when it did.</summary>
    public string? Error { get; set; }
}

/// <summary>
/// A decomposed goal.
///
/// Held in memory for the life of a run rather than persisted as its own entity. The durable record
/// is the workflow's step rows, which already exist and already survive a restart; a second
/// persisted representation of the same thing would be a second source of truth about what happened.
/// </summary>
public sealed class Plan
{
    [Required]
    [Description("One sentence stating what the whole plan must achieve.")]
    [StringLength(500, MinimumLength = 5)]
    public string Objective { get; set; } = string.Empty;

    [Required]
    [Description("The steps, in a sensible order. Three to six is usually right.")]
    public IList<PlanStep> Steps { get; set; } = [];

    /// <summary>Steps whose dependencies have all succeeded and which have not run yet.</summary>
    public IReadOnlyList<PlanStep> Ready() =>
        Steps.Where(step => step.Status == PlanStepStatus.Pending
                && step.DependsOn.All(id =>
                    Steps.FirstOrDefault(other =>
                        string.Equals(other.Id, id, StringComparison.OrdinalIgnoreCase))
                        is { Status: PlanStepStatus.Succeeded }))
            .ToList();

    public bool IsComplete() =>
        Steps.All(step => step.Status is PlanStepStatus.Succeeded
            or PlanStepStatus.Failed or PlanStepStatus.Skipped);

    /// <summary>
    /// Marks every step that can no longer run.
    ///
    /// Without this a plan whose first step failed would spin: nothing is ready, nothing is
    /// running, and nothing is finished either. Called after each failure so the run ends with an
    /// honest account of which steps were abandoned rather than merely never reached.
    /// </summary>
    public void SkipUnreachable()
    {
        bool changed;

        do
        {
            changed = false;

            foreach (var step in Steps.Where(step => step.Status == PlanStepStatus.Pending))
            {
                var blocked = step.DependsOn.Any(id =>
                    Steps.FirstOrDefault(other =>
                        string.Equals(other.Id, id, StringComparison.OrdinalIgnoreCase))
                        is null or { Status: PlanStepStatus.Failed or PlanStepStatus.Skipped });

                if (blocked)
                {
                    step.Status = PlanStepStatus.Skipped;
                    step.Error = "A step this depended on did not succeed.";
                    changed = true;
                }
            }
        }
        while (changed);
    }
}
