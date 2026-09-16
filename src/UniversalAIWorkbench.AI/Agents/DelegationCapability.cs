using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Agents;

public sealed class DelegateArguments
{
    [Required]
    [Description("The agent to hand this to. It must be one your definition lists as a sub-agent.")]
    [StringLength(64, MinimumLength = 1)]
    public string Agent { get; set; } = string.Empty;

    [Required]
    [Description(
        "What you want it to do, written as a complete instruction. It cannot see your "
        + "conversation, so anything it needs must be in here.")]
    [StringLength(2_000, MinimumLength = 3)]
    public string Task { get; set; } = string.Empty;
}

/// <summary>
/// Hands a piece of work to another agent.
///
/// Three bounds, and each closes a hole the other two do not:
///
/// <b>An allow-list.</b> Delegation reaches tools the delegating agent was not given, so an agent
/// restricted to reading orders that could delegate to one which cancels them would be able to
/// cancel orders through one level of indirection - with its own capability list still looking
/// intact. Only agents named in the parent's definition are reachable.
///
/// <b>A depth limit.</b> Each level multiplies the model calls one request can make, and a cycle -
/// A delegates to B delegates to A - would do so without limit. Depth is the cheapest bound that
/// cannot be argued with: it needs no cycle detection and no agent to behave well.
///
/// <b>A shared budget.</b> The sub-agent's tokens land on the same run ledger as the parent's, so
/// delegation cannot be used to get a second allowance. This is not enforced here - it falls out of
/// the ledger being ambient to the run - but it is the reason this is safe to allow at all.
///
/// The caller is unchanged. A sub-agent runs as the person who made the request, with their
/// permissions, so nothing about delegation can reach data they could not reach themselves.
/// </summary>
public sealed class DelegationCapability : Capability<DelegateArguments>
{
    private readonly AgentRuntime _runtime;
    private readonly ILogger<DelegationCapability> _logger;

    public DelegationCapability(AgentRuntime runtime, ILogger<DelegationCapability> logger)
    {
        _runtime = runtime;
        _logger = logger;
    }

    public override CapabilityDescriptor Descriptor => new()
    {
        Name = "delegate_to_agent",

        Description =
            "Hands a self-contained piece of work to another agent and returns what it found. Use "
            + "it when the work needs tools or knowledge you do not have. The agent cannot see this "
            + "conversation, so state everything it needs.",

        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "agent": { "type": "string", "description": "The sub-agent to ask." },
                "task": { "type": "string", "description": "A complete, self-contained instruction." }
              },
              "required": ["agent", "task"]
            }
            """),

        // Read, because delegating changes nothing by itself. What the sub-agent then does is
        // authorized on its own terms by the same invoker, against the same caller - a delegated
        // high-risk action still stops at the approval gate.
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.WorkflowExecute,

        // Meaningless outside a run, like ask_user: there is no parent, no allow-list and no
        // shared budget for an external caller to delegate within.
        ExposeViaMcp = false,

        // Far longer than the 30 seconds a tool gets, because this is not a tool call - it is a
        // whole agent run, with its own planning and model calls. Measured: a delegation to the
        // data agent on local hardware took longer than the default and was killed mid-flight,
        // leaving the sub-agent's work complete and the parent's step stuck at running.
        //
        // Still bounded, and bounded twice over: the run's own timeout and its step, tool and
        // token budgets all apply to the sub-agent, so this ceiling is a backstop rather than the
        // thing actually limiting the work.
        Timeout = TimeSpan.FromMinutes(10)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        DelegateArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        var scope = AmbientDelegation.Current;

        if (scope is null)
        {
            return Error.Validation(
                "delegate.not_in_a_run",
                "Delegation only works inside an agent run.");
        }

        if (!scope.CanDelegate)
        {
            // Depth, not a cycle check. A run that has already delegated twice stops, whether or
            // not the chain loops.
            _logger.LogWarning(
                "{Parent} tried to delegate to {Agent} at depth {Depth}; the limit is {Max}.",
                scope.ParentAgent, arguments.Agent, scope.Depth, DelegationScope.MaxDepth);

            return Error.Validation(
                "delegate.too_deep",
                $"Delegation is limited to {DelegationScope.MaxDepth} levels. Do this work yourself "
                + "or report what you have.");
        }

        if (!scope.Permits(arguments.Agent))
        {
            // Refused by name, with the permitted list, because the model can act on that - it may
            // have a suitable agent available and picked the wrong one.
            return Error.Validation(
                "delegate.not_permitted",
                scope.Allowed.Count == 0
                    ? $"'{scope.ParentAgent}' may not delegate to any agent."
                    : $"'{scope.ParentAgent}' may only delegate to: {string.Join(", ", scope.Allowed)}.");
        }

        var task = new AgentTask(
            scope.RunId,
            scope.ParentAgent,
            arguments.Agent,
            arguments.Task,
            scope.Depth + 1,
            scope.TenantId,
            scope.CorrelationId);

        _logger.LogInformation(
            "{Parent} delegated to {Agent} at depth {Depth} on run {RunId}.",
            task.ParentAgent, task.Agent, task.Depth, task.ParentRunId);

        // Recorded as a step of the parent's, so the run's history reads as a tree: this row names
        // who delegated and to whom, and the sub-agent's own steps follow under its own name.
        //
        // A concurrent step handle rather than the sequential pair, because a delegation happens
        // inside a tool call and two of those can be in flight at once - the sequential methods
        // keep one current step on the context and the second would overwrite the first.
        var step = await scope.Context
            .BeginConcurrentStepAsync(
                scope.ParentAgent, $"Delegate to {arguments.Agent}", cancellationToken)
            .ConfigureAwait(false);

        if (step is null)
        {
            // Out of step budget. Delegating consumes one like any other step, which is the point:
            // it must not be a way to do more work than the run was allowed.
            return Error.Workflow(
                "delegate.step_limit",
                "The run reached its step limit, so there was no room to delegate.");
        }

        // The sub-agent gets the task and nothing else. An isolated context is the point: it has
        // not seen the parent's conversation, so anything it acts on was stated deliberately rather
        // than inherited by accident.
        //
        // Its steps are isolated too. The sub-agent begins steps of its own, and the context tracks
        // a single current step - so without this the parent's step is overwritten and never
        // completes, which is exactly what the first working delegation left behind.
        Result<AgentRunResult> run;

        using (scope.Context.IsolateCurrentStep())
        {
            run = await _runtime
                .RunAsync(arguments.Agent, arguments.Task, scope.Context, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!run.IsSuccess)
        {
            await step.FailAsync(run.Error!.Message, cancellationToken).ConfigureAwait(false);

            // Returned as a failed result rather than thrown: the parent asked a question and
            // deserves to be told it could not be answered, so it can try another way.
            return Error.Workflow(
                "delegate.failed",
                $"'{arguments.Agent}' could not complete the task: {run.Error!.Message}");
        }

        var result = new AgentResult(
            arguments.Agent, run.Value.Answer, run.Value.Complete, run.Value.Steps);

        await step
            .CompleteAsync($"{arguments.Agent} answered in {result.Steps} step(s).", cancellationToken)
            .ConfigureAwait(false);

        return new CapabilityOutput(
            result,
            $"{arguments.Agent} reported back after {result.Steps} step(s).");
    }
}
