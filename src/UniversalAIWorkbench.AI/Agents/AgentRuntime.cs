using System.Diagnostics;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Planning;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Quotas;
using UniversalAIWorkbench.Application.Planning;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.AI.Agents;

/// <summary>
/// Runs an agent from its definition.
///
/// The point is that an agent is data. Before this, "an agent" meant a C# class that composed a
/// prompt, some tools and a loop - so a new one meant editing the product, and the three that
/// existed each implemented their own version of the same structure. Here the structure lives once
/// and the definition chooses which shape of it applies.
///
/// It runs **on** the existing engine rather than beside it. The caller is a workflow, so everything
/// the engine already guarantees applies unchanged: step and tool-call ceilings, the timeout,
/// persistence per transition, the journal, checkpointing, and one capability gate. An agent runtime
/// that owned its own loop would have to re-earn every one of those, and would eventually differ
/// from them in some small way nobody noticed.
///
/// What it adds on top: mode, budget, evaluation, and interrupts.
/// </summary>
public sealed class AgentRuntime
{
    private readonly AgentRegistry _registry;
    private readonly WorkbenchAgents _factory;
    private readonly PlanExecutor _planner;
    private readonly IEnumerable<IAgentEvaluator> _evaluators;
    private readonly IRunJournal _journal;
    private readonly ILogger<AgentRuntime> _logger;

    public AgentRuntime(
        AgentRegistry registry,
        WorkbenchAgents factory,
        PlanExecutor planner,
        IEnumerable<IAgentEvaluator> evaluators,
        IRunJournal journal,
        ILogger<AgentRuntime> logger)
    {
        _registry = registry;
        _factory = factory;
        _planner = planner;
        _evaluators = evaluators;
        _journal = journal;
        _logger = logger;
    }

    public async Task<Result<AgentRunResult>> RunAsync(
        string agentName,
        string goal,
        IWorkflowContext context,
        CancellationToken cancellationToken)
    {
        var resolved = _registry.Resolve(agentName);

        if (!resolved.IsSuccess)
        {
            return Result<AgentRunResult>.Failure(resolved.Error!);
        }

        var definition = resolved.Value;
        var budget = new BudgetGuard(definition.Budget, _logger);

        // The delegation scope for this agent: who it may hand work to, and how deep it already
        // is. Nested rather than replaced, so a sub-agent's own delegations are counted from the
        // parent's depth - otherwise every level would think it was the first and the bound would
        // never be reached.
        var parent = AmbientDelegation.Current;

        using var delegation = AmbientDelegation.Use(new DelegationScope(
            context.ExecutionId,
            definition.Name,
            definition.SubAgents.ToList(),
            parent is null ? 0 : parent.Depth + 1,
            AmbientTenant.Current ?? "unknown",
            context.ExecutionId.ToString(),
            context));

        var produced = definition.Mode switch
        {
            AgentMode.SingleTurn => await SingleTurnAsync(definition, goal, context, cancellationToken)
                .ConfigureAwait(false),

            AgentMode.PlanAndExecute => await PlanAndExecuteAsync(
                    definition, goal, context, budget, cancellationToken).ConfigureAwait(false),

            _ => await ToolLoopAsync(definition, goal, context, cancellationToken).ConfigureAwait(false)
        };

        if (!produced.IsSuccess)
        {
            return Result<AgentRunResult>.Failure(produced.Error!);
        }

        var result = produced.Value;

        // Evaluated after the work, not during it. An evaluator judges an answer; running one
        // against a half-finished run would be judging a draft nobody proposed.
        var verdict = await EvaluateAsync(definition, goal, result, context, cancellationToken)
            .ConfigureAwait(false);

        if (verdict is { Passed: false })
        {
            // Reported rather than silently retried. A failed check on a run that has already spent
            // its budget is information the caller needs, and quietly re-running would double the
            // cost to hide it.
            return Error.Workflow(
                "agent.answer_rejected",
                $"The agent's answer did not pass its checks: {verdict.Reason}");
        }

        return Result<AgentRunResult>.Success(result);
    }

    /// <summary>One model call. No tools, no loop.</summary>
    private async Task<Result<AgentRunResult>> SingleTurnAsync(
        AgentDefinition definition,
        string goal,
        IWorkflowContext context,
        CancellationToken cancellationToken)
    {
        if (!await context.BeginStepAsync(definition.Name, "Answer", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        // No tools, deliberately - not "the tools it happens to have". A SingleTurn agent that
        // received tools would silently become a ToolLoop agent that stops after one turn, which is
        // a worse thing than either mode.
        var agent = _factory.CreateFrom(definition, []);

        if (!agent.IsSuccess)
        {
            await context.FailStepAsync(agent.Error!.Message, cancellationToken);
            return Result<AgentRunResult>.Failure(agent.Error);
        }

        var response = await agent.Value.RunAsync(goal, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var text = response.Text ?? string.Empty;
        await context.CompleteStepAsync(Summarise(text), cancellationToken);

        return Result<AgentRunResult>.Success(new AgentRunResult(text, Steps: 1, Evidence: []));
    }

    /// <summary>A model call that may use tools, bounded by the engine's tool budget.</summary>
    private async Task<Result<AgentRunResult>> ToolLoopAsync(
        AgentDefinition definition,
        string goal,
        IWorkflowContext context,
        CancellationToken cancellationToken)
    {
        if (!await context.BeginStepAsync(definition.Name, "Work on the goal", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        var agent = _factory.CreateFrom(definition, context.Tools);

        if (!agent.IsSuccess)
        {
            await context.FailStepAsync(agent.Error!.Message, cancellationToken);
            return Result<AgentRunResult>.Failure(agent.Error);
        }

        var before = context.RemainingToolCalls;

        var response = await agent.Value.RunAsync(goal, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var text = response.Text ?? string.Empty;
        var used = before - context.RemainingToolCalls;

        await context.CompleteStepAsync(
            $"Answered using {used} tool call(s).", cancellationToken);

        // Tool calls are the evidence for a tool loop: an answer produced without any is an answer
        // the model wrote from memory, which is exactly what the grounding check is looking for.
        return Result<AgentRunResult>.Success(new AgentRunResult(
            text,
            Steps: 1,
            Evidence: used > 0 ? [$"{used} tool call(s) returned data"] : []));
    }

    /// <summary>Decompose, run, evaluate, replan. Delegates to the existing plan executor.</summary>
    private async Task<Result<AgentRunResult>> PlanAndExecuteAsync(
        AgentDefinition definition,
        string goal,
        IWorkflowContext context,
        BudgetGuard budget,
        CancellationToken cancellationToken)
    {
        var interrupted = AgentInterrupt.None;

        // Scoped to this run. The tool factory and the chat pipeline are cached singletons, so
        // there is no per-run object to hand a collector to - see AmbientClarification.
        var clarification = AmbientClarification.Begin();

        var execution = await _planner.ExecuteAsync(
                goal,
                definition.Capabilities.ToList(),
                context,
                async (step, inputs, token) =>
                {
                    // Checked between steps, never mid-call. A model call cannot be stopped halfway
                    // and refunded, so the only honest place to stop is at a boundary.
                    if (budget.Exceeded(out var reason))
                    {
                        interrupted = AgentInterrupt.BudgetExhausted;

                        await _journal
                            .AppendAsync(context.ExecutionId, RunEventType.InterruptRaised, token,
                                definition.Name, new { kind = "budget", reason })
                            .ConfigureAwait(false);

                        return Error.Workflow(PlanErrors.BudgetExhausted, reason!);
                    }

                    var outcome = await RunStepAsync(definition, step, inputs, context, token)
                        .ConfigureAwait(false);

                    // Checked after the step, not before: the question is raised by a tool call
                    // inside it, and the step that asked has still done useful work worth keeping.
                    //
                    // Stopping here rather than letting the plan run on is the whole point. An
                    // agent that asked a question and then carried on would answer it itself,
                    // which is precisely the guess the tool exists to replace.
                    if (clarification.Request is { } question)
                    {
                        interrupted = AgentInterrupt.NeedsClarification;

                        await _journal
                            .AppendAsync(context.ExecutionId, RunEventType.InterruptRaised, token,
                                definition.Name,
                                new { kind = "clarification", question = question.Question })
                            .ConfigureAwait(false);

                        return Error.Workflow(PlanErrors.NeedsClarification, question.Question);
                    }

                    return outcome;
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (!execution.IsSuccess)
        {
            return Result<AgentRunResult>.Failure(execution.Error!);
        }

        var plan = execution.Value.Plan;

        var evidence = plan.Steps
            .Where(step => step.Status == PlanStepStatus.Succeeded && step.Result is not null)
            .Select(step => $"{step.Description}: {step.Result}")
            .ToList();

        if (evidence.Count == 0 && interrupted == AgentInterrupt.None)
        {
            // Every step failed. Reporting that plainly beats composing an answer from nothing,
            // which is how a confident empty answer gets manufactured.
            return Error.Workflow(
                "agent.no_progress",
                "None of the planned steps could be completed.");
        }

        return Result<AgentRunResult>.Success(new AgentRunResult(
            Compose(goal, plan, interrupted),
            interrupted,
            interrupted switch
            {
                AgentInterrupt.BudgetExhausted =>
                    "The run reached its budget and stopped with what it had established.",

                // The question itself, verbatim. This is what a person is shown and what they
                // answer, so paraphrasing it here would change what they were asked.
                AgentInterrupt.NeedsClarification => clarification.Request?.Question,

                _ => null
            },
            plan.Steps.Count,
            execution.Value.Replans,
            evidence));
    }

    private async Task<Result<string>> RunStepAsync(
        AgentDefinition definition,
        PlanStep step,
        IReadOnlyList<PlanStep> inputs,
        IWorkflowContext context,
        CancellationToken cancellationToken)
    {
        var agent = _factory.CreateFrom(definition, context.Tools);

        if (!agent.IsSuccess)
        {
            return Result<string>.Failure(agent.Error!);
        }

        var instruction = inputs.Count == 0
            ? step.Description
            : $"""
               {step.Description}

               Established by earlier steps:
               {string.Join("\n", inputs.Select(input => $"- {input.Description}: {input.Result}"))}
               """;

        try
        {
            var response = await agent.Value
                .RunAsync(instruction, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var text = response.Text;

            return string.IsNullOrWhiteSpace(text)
                // An empty answer is a failed step, not a successful empty one. Treating it as
                // success would let a step that established nothing satisfy those depending on it.
                ? Error.Dependency("agent.step_empty", "The agent returned nothing for this step.")
                : Result<string>.Success(text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Agent step '{Step}' failed.", step.Id);
            return Error.Dependency("agent.step_failed", ex.Message);
        }
    }

    /// <summary>
    /// Runs the agent's checks, deterministic ones first.
    ///
    /// First failure wins and stops the rest. A second opinion on an answer already known to be
    /// unusable costs a model call to tell you something you know.
    /// </summary>
    private async Task<EvaluationVerdict?> EvaluateAsync(
        AgentDefinition definition,
        string goal,
        AgentRunResult result,
        IWorkflowContext context,
        CancellationToken cancellationToken)
    {
        if (definition.Evaluators.Count == 0)
        {
            return null;
        }

        // A budget interrupt is not an answer to judge. The run stopped on purpose and is returning
        // what it had; failing it for being incomplete would turn a working ceiling into an error.
        if (result.Interrupt == AgentInterrupt.BudgetExhausted)
        {
            return null;
        }

        var answer = new AgentAnswer(goal, result.Answer, result.Evidence ?? []);

        var selected = definition.Evaluators
            .Select(name => _evaluators.FirstOrDefault(evaluator =>
                string.Equals(evaluator.Name, name, StringComparison.OrdinalIgnoreCase)))
            .Where(evaluator => evaluator is not null)
            .Select(evaluator => evaluator!)
            .OrderByDescending(evaluator => evaluator.IsDeterministic)
            .ToList();

        var missing = definition.Evaluators
            .Where(name => selected.All(evaluator =>
                !string.Equals(evaluator.Name, name, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (missing.Count > 0)
        {
            // Logged rather than thrown. An agent naming an evaluator nobody registered is a
            // configuration mistake, and failing the run would make a missing check look like a
            // bad answer - but running on silently would mean a check somebody asked for never
            // happened and nothing said so.
            _logger.LogWarning(
                "Agent '{Agent}' names evaluator(s) that are not registered: {Missing}.",
                definition.Name, string.Join(", ", missing));
        }

        foreach (var evaluator in selected)
        {
            var verdict = await evaluator.EvaluateAsync(answer, cancellationToken).ConfigureAwait(false);

            if (!verdict.Passed)
            {
                await _journal
                    .AppendAsync(context.ExecutionId, RunEventType.StepFailed, cancellationToken,
                        $"evaluator:{evaluator.Name}", new { reason = verdict.Reason })
                    .ConfigureAwait(false);

                return verdict;
            }
        }

        return EvaluationVerdict.Pass();
    }

    /// <summary>
    /// Composes the answer from what the steps established.
    ///
    /// Deterministic, and no model call. A composition step would be a model asked to summarise
    /// results it did not produce, whose only power is to introduce a claim none of them contained.
    /// </summary>
    private static string Compose(string goal, Plan plan, AgentInterrupt interrupt)
    {
        var lines = new List<string> { goal, string.Empty };

        foreach (var step in plan.Steps)
        {
            var body = step.Status switch
            {
                PlanStepStatus.Succeeded => step.Result,
                PlanStepStatus.Failed => $"could not be established - {step.Error}",
                PlanStepStatus.Skipped => "not attempted, because something it needed failed",
                _ => "not reached"
            };

            lines.Add($"- {step.Description}: {body}");
        }

        if (interrupt == AgentInterrupt.BudgetExhausted)
        {
            lines.Add(string.Empty);
            lines.Add("This run stopped at its budget. Everything above was established before it did.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string Summarise(string value) =>
        string.IsNullOrWhiteSpace(value) ? "The agent produced no answer."
        : value.Length <= 200 ? value
        : value[..200] + "…";
}

/// <summary>
/// Watches an agent's budget between steps.
///
/// Only the parts the engine does not already enforce. Steps and tool calls are the engine's job and
/// it does them properly; tokens and wall clock against an agent's own ceiling are not, because the
/// engine knows the deployment's limits and has never heard of this agent.
/// </summary>
internal sealed class BudgetGuard
{
    private readonly AgentBudget? _budget;
    private readonly ILogger _logger;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly RunTokenReading _start;

    public BudgetGuard(AgentBudget? budget, ILogger logger)
    {
        _budget = budget;
        _logger = logger;

        // Measured from here rather than from the run's beginning: the budget belongs to the agent,
        // and a workflow that did other work first should not spend the agent's allowance on it.
        _start = AmbientRunTokens.Current?.Read() ?? default;
    }

    public bool Exceeded(out string? reason)
    {
        reason = null;

        if (_budget is null)
        {
            return false;
        }

        if (_budget.MaxDurationSeconds is { } seconds && _elapsed.Elapsed.TotalSeconds > seconds)
        {
            reason = $"The agent's {seconds}s time budget was reached.";
        }
        else if (_budget.MaxTokens is { } maxTokens)
        {
            var (input, output) = _start.Since(AmbientRunTokens.Current?.Read() ?? default);
            var spent = (input ?? 0) + (output ?? 0);

            if (spent > maxTokens)
            {
                reason = $"The agent's {maxTokens:N0}-token budget was reached after {spent:N0}.";
            }
        }

        // Money, checked the same way and for the same reason: between steps, because a model call
        // cannot be stopped halfway and refunded. A run that crosses the line stops with what it
        // has established rather than failing, which is why this raises an interrupt and not an
        // error.
        //
        // Null cost means no priced call has been made, and a cost budget cannot stop a run whose
        // price nobody has stated. The token and duration budgets still bound it.
        if (reason is null
            && _budget.MaxCost is { } maxCost
            && AmbientRunTokens.Current?.Cost is { } spentMoney
            && spentMoney > maxCost)
        {
            reason = $"The agent's {maxCost} cost budget was reached after {spentMoney:0.####}.";
        }

        if (reason is not null)
        {
            _logger.LogInformation("Agent run stopped at its budget: {Reason}", reason);
            return true;
        }

        return false;
    }
}
