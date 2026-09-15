using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Planning;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.AI.Planning;

/// <param name="Plan">The plan as it finished, including which steps were skipped and why.</param>
/// <param name="Replans">How many times the plan was revised. Reported, because a run that needed
/// three attempts and one that needed none are different events even when both end in an answer.</param>
public sealed record PlanExecution(Plan Plan, int Replans);

/// <summary>
/// Runs a plan: act, observe, evaluate, and replan when something fails.
///
/// This is the loop the platform did not have. Workflows were straight-line sequences - gather,
/// analyse, validate - where a failed step either aborted the run or was skipped with a warning.
/// Validation could disagree with an analysis and the only effect was a lowered confidence number;
/// nothing was ever attempted differently.
///
/// Three properties it keeps, each of which is the difference between an agent and a runaway:
///
/// The step budget belongs to the workflow engine, not to this. Every step goes through
/// BeginStepAsync, so a plan cannot spend more steps than the run was allotted however many times
/// it replans.
///
/// Replanning is capped and is never a retry of the same step in the same way. An agent that
/// replans freely is one that fails, proposes something similar, and fails again.
///
/// A step that fails does not silently vanish. Steps depending on it are marked skipped, so the
/// answer can say what it is missing rather than quietly answering less.
/// </summary>
public sealed class PlanExecutor
{
    private readonly Planner _planner;
    private readonly IOptionsMonitor<PlanningOptions> _options;
    private readonly ILogger<PlanExecutor> _logger;

    public PlanExecutor(
        Planner planner,
        IOptionsMonitor<PlanningOptions> options,
        ILogger<PlanExecutor> logger)
    {
        _planner = planner;
        _options = options;
        _logger = logger;
    }

    /// <param name="runStep">
    /// Carries out one step and returns what it established. Supplied by the caller rather than
    /// built here, because what a step means depends on the workflow - one may hand it to an agent
    /// with tools, another may answer it from documents.
    /// </param>
    public async Task<Result<PlanExecution>> ExecuteAsync(
        string goal,
        IReadOnlyList<string> capabilities,
        IWorkflowContext context,
        Func<PlanStep, IReadOnlyList<PlanStep>, CancellationToken, Task<Result<string>>> runStep,
        CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;

        if (!await context.BeginStepAsync("Planner", "Plan the work", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        var planned = await _planner.PlanAsync(goal, capabilities, cancellationToken).ConfigureAwait(false);

        if (!planned.IsSuccess)
        {
            await context.FailStepAsync(planned.Error!.Message, cancellationToken);
            return Result<PlanExecution>.Failure(planned.Error!);
        }

        var plan = planned.Value;

        await context.CompleteStepAsync(
            $"Planned {plan.Steps.Count} step(s): {string.Join("; ", plan.Steps.Select(s => s.Description))}",
            cancellationToken);

        var replans = 0;

        while (!plan.IsComplete())
        {
            var ready = plan.Ready();

            if (ready.Count == 0)
            {
                // Nothing runnable and nothing finished means everything left is blocked behind a
                // failure. Mark it so the loop ends with an honest account rather than spinning.
                plan.SkipUnreachable();

                if (!plan.IsComplete())
                {
                    // Should be unreachable: the validator rejects cycles, which is the only other
                    // way to get here. Treated as a fault rather than looped on, because a plan the
                    // executor cannot advance is a bug and silence would hide it.
                    _logger.LogError("A validated plan stalled with no runnable steps.");
                    return Error.Workflow("plan.stalled", "The plan could not be advanced.");
                }

                break;
            }

            // Bounded parallelism. A plan is a graph so independent steps can overlap, but each
            // holds a model conversation and a local runtime serving several completes none faster.
            var batch = ready.Take(options.MaxParallelSteps).ToList();

            var outcomes = await Task.WhenAll(batch.Select(step =>
                    RunOneAsync(step, plan, context, runStep, cancellationToken)))
                .ConfigureAwait(false);

            if (outcomes.Any(outcome => outcome == StepOutcome.OutOfBudget))
            {
                // The engine refused a step. Answering with what we have is the right behaviour at
                // a ceiling - throwing would discard the work already done to enforce a bound that
                // has already done its job.
                plan.SkipUnreachable();
                break;
            }

            if (outcomes.Any(outcome => outcome == StepOutcome.Failed)
                && replans < options.MaxReplans
                && !plan.IsComplete())
            {
                replans++;

                _logger.LogInformation(
                    "A plan step failed; replanning ({Attempt} of {Max}).", replans, options.MaxReplans);

                if (!await context.BeginStepAsync("Planner", $"Revise the plan (attempt {replans})", cancellationToken))
                {
                    plan.SkipUnreachable();
                    break;
                }

                var revised = await _planner
                    .ReplanAsync(goal, plan, capabilities, cancellationToken)
                    .ConfigureAwait(false);

                if (!revised.IsSuccess)
                {
                    // A failed revision is not a failed run. The work that succeeded still stands,
                    // and reporting it beats discarding it because the recovery attempt did not
                    // parse.
                    await context.FailStepAsync(revised.Error!.Message, cancellationToken);
                    plan.SkipUnreachable();
                    break;
                }

                await context.CompleteStepAsync(
                    $"Revised to {revised.Value.Steps.Count} step(s)", cancellationToken);

                // Results already established are carried into the revised plan by the prompt, and
                // the new plan replaces the old one wholesale. Merging them would produce a plan
                // neither the model nor the executor proposed.
                plan = revised.Value;
            }
            else
            {
                plan.SkipUnreachable();
            }
        }

        return Result<PlanExecution>.Success(new PlanExecution(plan, replans));
    }

    private enum StepOutcome
    {
        Succeeded,
        Failed,

        /// <summary>The engine refused the step because the run is at its ceiling.</summary>
        OutOfBudget
    }

    private static async Task<StepOutcome> RunOneAsync(
        PlanStep step,
        Plan plan,
        IWorkflowContext context,
        Func<PlanStep, IReadOnlyList<PlanStep>, CancellationToken, Task<Result<string>>> runStep,
        CancellationToken cancellationToken)
    {
        // A scope rather than the context's "current step", because several of these run at once.
        // The sequential API keeps one current step and the second starter overwrites the first,
        // so completing one completes the wrong row and the other stays Running for ever.
        var scope = await context
            .BeginConcurrentStepAsync("Agent", step.Description, cancellationToken)
            .ConfigureAwait(false);

        if (scope is null)
        {
            return StepOutcome.OutOfBudget;
        }

        step.Status = PlanStepStatus.Running;

        // Only what this step declared it needed. Handing it every earlier result would make the
        // dependency graph decorative and grow the prompt with each step.
        var inputs = step.DependsOn
            .Select(id => plan.Steps.FirstOrDefault(other =>
                string.Equals(other.Id, id, StringComparison.OrdinalIgnoreCase)))
            .Where(other => other is { Status: PlanStepStatus.Succeeded })
            .Select(other => other!)
            .ToList();

        var result = await runStep(step, inputs, cancellationToken).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            step.Status = PlanStepStatus.Succeeded;
            step.Result = result.Value;

            await scope.CompleteAsync(Summarise(result.Value), cancellationToken);
            return StepOutcome.Succeeded;
        }

        step.Status = PlanStepStatus.Failed;
        step.Error = result.Error!.Message;

        await scope.FailAsync(result.Error!.Message, cancellationToken);
        return StepOutcome.Failed;
    }

    private static string Summarise(string value) =>
        value.Length <= 200 ? value : value[..200] + "…";
}
