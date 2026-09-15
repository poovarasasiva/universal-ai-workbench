using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.AI.Planning;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Planning;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.AI.Workflows;

/// <summary>
/// A goal, decomposed and carried out.
///
/// Every other workflow here is a hand-written sequence: the steps and their order are C#, decided
/// when the workflow was written. That is the right shape when the work is always the same -
/// investigating an incident really does mean gather, analyse, validate, in that order.
///
/// This one is for when it is not. The plan comes from the model, each step is delegated to an
/// agent, and a failed step causes the rest to be reconsidered rather than abandoned.
///
/// What it does NOT do, deliberately: it never decides what it is allowed to do. The capability
/// allow-list is the workflow's, the tools are bound to the caller, and every call still passes the
/// same three gates. A plan is a proposal about ordering, not a grant of authority - which is why
/// the planner is given capability names for context and its steps are intents rather than tool
/// calls.
/// </summary>
public sealed class GoalWorkflow : IWorkflow
{
    private readonly PlanExecutor _executor;
    private readonly AgentRegistry _agents;
    private readonly WorkbenchAgents _factory;
    private readonly ILogger<GoalWorkflow> _logger;

    public GoalWorkflow(
        PlanExecutor executor,
        AgentRegistry agents,
        WorkbenchAgents factory,
        ILogger<GoalWorkflow> logger)
    {
        _executor = executor;
        _agents = agents;
        _factory = factory;
        _logger = logger;
    }

    public WorkflowDefinition Definition => new()
    {
        Name = "goal",

        // Not routable. It plans its own steps, so selecting it for a request nobody named would
        // start open-ended work off the back of a guess. It is chosen deliberately or not at all.
        Routable = false,
        Description = "Decomposes a goal into steps, delegates each to an agent, and revises the plan when a step fails.",
        RequiredPermission = Domain.Security.Permissions.WorkflowExecute,

        // The same allow-list the data agent has. A planning workflow must not be a way to reach
        // capabilities the hand-written workflows were not trusted with: the plan is written by a
        // model, and widening the surface because the ordering is dynamic would be exactly
        // backwards.
        RequiredCapabilities = new HashSet<string>(StringComparer.Ordinal)
        {
            "get_order_status",
            "get_customer_orders",
            "search_orders",
            "get_customer",
            "search_customers",
            "search_incidents"
        },

        Limits = new WorkflowLimits(MaxSteps: 12)
    };

    public async Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request,
        IWorkflowContext context,
        CancellationToken cancellationToken)
    {
        var capabilities = context.Tools.Select(tool => tool.Name).ToList();

        var execution = await _executor
            .ExecuteAsync(
                request.Input,
                capabilities,
                context,
                (step, inputs, token) => RunStepAsync(step, inputs, context, token),
                cancellationToken)
            .ConfigureAwait(false);

        if (!execution.IsSuccess)
        {
            return Result<WorkflowResult>.Failure(execution.Error!);
        }

        var plan = execution.Value.Plan;

        var succeeded = plan.Steps.Where(step => step.Status == PlanStepStatus.Succeeded).ToList();

        if (succeeded.Count == 0)
        {
            // Every step failed. Reporting that plainly beats composing an answer from nothing,
            // which is how a confident empty answer gets manufactured.
            return Error.Workflow(
                "goal.no_progress",
                "None of the planned steps could be completed. "
                + string.Join(" ", plan.Steps.Select(step => step.Error).Where(e => e is not null)));
        }

        return Result<WorkflowResult>.Success(new WorkflowResult
        {
            Answer = Compose(plan, execution.Value.Replans)
        });
    }

    /// <summary>
    /// Carries out one step by delegating it to an agent.
    ///
    /// This is the multi-agent part, and it is deliberately delegation rather than conversation.
    /// Agents do not talk to each other: the executor hands a step to one agent, takes its result,
    /// and hands the next step to whichever agent suits it. A mesh of agents negotiating would add
    /// coordination turns - each one a model round trip - and more places for an instruction to be
    /// misread, to solve an ordering problem the plan has already solved.
    /// </summary>
    private async Task<Result<string>> RunStepAsync(
        PlanStep step,
        IReadOnlyList<PlanStep> inputs,
        IWorkflowContext context,
        CancellationToken cancellationToken)
    {
        // One agent today, chosen by name. The selection point exists so a step can be routed to a
        // specialist later without changing the executor - and resolving through the registry means
        // a deployment can redefine what "data" means without touching this code.
        var definition = _agents.Resolve("data");

        if (!definition.IsSuccess)
        {
            return Result<string>.Failure(definition.Error!);
        }

        var agent = _factory.CreateFrom(definition.Value, context.Tools);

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
                // success would let a step that established nothing satisfy the steps depending
                // on it.
                ? Error.Dependency("goal.step_empty", "The agent returned nothing for this step.")
                : Result<string>.Success(text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Plan step '{Step}' failed.", step.Id);
            return Error.Dependency("goal.step_failed", ex.Message);
        }
    }

    /// <summary>
    /// Builds the answer from what the steps established.
    ///
    /// Deterministic assembly rather than a final model call. A summarising pass over an already
    /// structured set of results can only add claims the results do not contain, which is precisely
    /// what this platform spends its effort preventing elsewhere.
    ///
    /// Steps that failed or were skipped are named. An answer that quietly omits what it could not
    /// find out reads exactly like an answer that found everything.
    /// </summary>
    private static string Compose(Plan plan, int replans)
    {
        var builder = new System.Text.StringBuilder();

        builder.AppendLine(plan.Objective);
        builder.AppendLine();

        foreach (var step in plan.Steps.Where(step => step.Status == PlanStepStatus.Succeeded))
        {
            builder.AppendLine($"**{step.Description}**");
            builder.AppendLine(step.Result);
            builder.AppendLine();
        }

        var incomplete = plan.Steps
            .Where(step => step.Status is PlanStepStatus.Failed or PlanStepStatus.Skipped)
            .ToList();

        if (incomplete.Count > 0)
        {
            builder.AppendLine("**Not established**");

            foreach (var step in incomplete)
            {
                builder.AppendLine($"- {step.Description} ({step.Error ?? "not attempted"})");
            }

            builder.AppendLine();
        }

        if (replans > 0)
        {
            builder.AppendLine(
                $"_The plan was revised {replans} time(s) after a step did not succeed._");
        }

        return builder.ToString().TrimEnd();
    }
}
