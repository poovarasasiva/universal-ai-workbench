using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Planning;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;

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
    private readonly IPlanner _planner;
    private readonly IOptionsMonitor<PlanningOptions> _options;
    private readonly IRunCheckpointStore _checkpoints;
    private readonly IRunJournal _journal;
    private readonly ILogger<PlanExecutor> _logger;

    public PlanExecutor(
        IPlanner planner,
        IOptionsMonitor<PlanningOptions> options,
        IRunCheckpointStore checkpoints,
        IRunJournal journal,
        ILogger<PlanExecutor> logger)
    {
        _planner = planner;
        _options = options;
        _checkpoints = checkpoints;
        _journal = journal;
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

        // A checkpoint from an earlier attempt, if this run has been here before. The plan already
        // carries each step's status and result, so it is the checkpoint - there is no second
        // representation of progress to keep in step with the first.
        var resumed = await _checkpoints
            .LoadAsync<Plan>(context.ExecutionId, cancellationToken)
            .ConfigureAwait(false);

        Plan plan;
        var replans = 0;

        if (resumed is not null)
        {
            plan = resumed;

            var done = plan.Steps.Count(step => step.Status == PlanStepStatus.Succeeded);

            // Any step recorded as Running belonged to the attempt that died. It never completed,
            // so it must run again - left as Running it would block every step depending on it and
            // the plan would stall with nothing runnable.
            foreach (var step in plan.Steps.Where(step => step.Status == PlanStepStatus.Running))
            {
                step.Status = PlanStepStatus.Pending;
            }

            _logger.LogInformation(
                "Resuming run {ExecutionId} from a checkpoint: {Done} of {Total} step(s) already done.",
                context.ExecutionId, done, plan.Steps.Count);

            // The step rows for the completed steps already exist from the first attempt, so no
            // new ones are begun for them. That is the visible proof of resumption: the run's step
            // count does not grow by re-doing work.
        }
        else
        {
            if (!await context.BeginStepAsync("Planner", "Plan the work", cancellationToken))
            {
                return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
            }

            var planned = await _planner
                .PlanAsync(goal, capabilities, cancellationToken).ConfigureAwait(false);

            if (!planned.IsSuccess)
            {
                await context.FailStepAsync(planned.Error!.Message, cancellationToken);
                return Result<PlanExecution>.Failure(planned.Error!);
            }

            plan = planned.Value;

            await context.CompleteStepAsync(
                $"Planned {plan.Steps.Count} step(s): {string.Join("; ", plan.Steps.Select(s => s.Description))}",
                cancellationToken);

            await _journal
                .AppendAsync(context.ExecutionId, RunEventType.PlanRevised, cancellationToken,
                    "Initial plan", new { steps = plan.Steps.Count, replans = 0 })
                .ConfigureAwait(false);

            await SaveAsync(plan, context, cancellationToken).ConfigureAwait(false);
        }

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

            // Checkpointed as each step finishes, not after the batch. Saving per batch looked
            // right and was not: independent steps run together, so a kill partway through a batch
            // lost every step that had already succeeded in it. That is precisely what happened -
            // a resumed run skipped planning, correctly, and then re-ran a lookup it had already
            // done, because the only checkpoint on disk still said every step was pending.
            var outcomes = await Task.WhenAll(batch.Select(async step =>
                {
                    var outcome = await RunOneAsync(step, plan, context, runStep, cancellationToken)
                        .ConfigureAwait(false);

                    await SaveAsync(plan, context, cancellationToken).ConfigureAwait(false);

                    return outcome;
                }))
                .ConfigureAwait(false);

            if (outcomes.Any(outcome => outcome == StepOutcome.Interrupted))
            {
                // The engine refused a step. Answering with what we have is the right behaviour at
                // a ceiling - throwing would discard the work already done to enforce a bound that
                // has already done its job.
                plan.SkipUnreachable();
                break;
            }

            // Deliberately not gated on the plan still having pending steps. It used to be, and
            // that quietly excluded the strongest case for replanning: a plan whose only step
            // failed is "complete" in the sense that nothing is pending, while the goal it existed
            // to achieve was not met. A single-step plan therefore never got a second approach.
            //
            // Bounded by MaxReplans, which is what stops this becoming a loop.
            if (outcomes.Any(outcome => outcome == StepOutcome.Failed)
                && replans < options.MaxReplans)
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

                // Recorded so a revision is visible in the run's history. Without it the journal
                // shows only the first plan, and a run that recovered from a failed step looks
                // identical to one that never needed to.
                await _journal
                    .AppendAsync(context.ExecutionId, RunEventType.PlanRevised, cancellationToken,
                        $"Revision {replans}",
                        new { steps = revised.Value.Steps.Count, replans })
                    .ConfigureAwait(false);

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

    /// <summary>
    /// Writes the plan as the run's checkpoint.
    ///
    /// Best effort, like the journal. A checkpoint that fails to save costs a resumed run some
    /// repeated work; a checkpoint that fails a run that is working costs the answer.
    /// </summary>
    /// <summary>
    /// Serialises checkpoint writes.
    ///
    /// Steps run in parallel and all write the same plan object. Without this, two saves can
    /// serialise the same graph while a third mutates it, and the row that lands is a mixture of
    /// two moments - which is a worse thing to resume from than either of them.
    /// </summary>
    private readonly SemaphoreSlim _checkpointGate = new(1, 1);

    private async Task SaveAsync(
        Plan plan, IWorkflowContext context, CancellationToken cancellationToken)
    {
        await _checkpointGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var done = plan.Steps.Count(step => step.Status == PlanStepStatus.Succeeded);

            await _checkpoints
                .SaveAsync(context.ExecutionId, plan, done, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex, "Could not checkpoint run {ExecutionId}; a resume would repeat work.",
                context.ExecutionId);
        }
        finally
        {
            _checkpointGate.Release();
        }
    }

    private enum StepOutcome
    {
        Succeeded,
        Failed,

        /// <summary>The engine refused the step because the run is at its ceiling.</summary>
        /// <summary>
        /// The run stopped for a reason that is not this step's fault - a budget ceiling, or a
        /// question waiting on a person. Named for the category rather than for the budget,
        /// because it covers both and a name that mentions only one invites the next reader to
        /// add a second nearly-identical outcome.
        /// </summary>
        Interrupted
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
            return StepOutcome.Interrupted;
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

        if (!result.IsSuccess && PlanErrors.StopsTheRun(result.Error!.Code))
        {
            // Not this step's failure - the run's. Either the budget is gone or the agent is
            // waiting on a person, and in both cases every remaining step would end the same way,
            // so the plan stops here rather than walking the rest of the graph to say so
            // repeatedly. Left Pending, not Failed: nothing about this step went wrong, and a
            // resumed run should be able to pick it up.
            step.Status = PlanStepStatus.Pending;
            await scope.FailAsync(result.Error.Message, cancellationToken).ConfigureAwait(false);

            return StepOutcome.Interrupted;
        }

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
