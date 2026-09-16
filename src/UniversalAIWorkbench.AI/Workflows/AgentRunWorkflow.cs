using System.Text.Json;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Workflows;

/// <summary>
/// Runs any configured agent as a workflow.
///
/// One workflow for every agent, rather than one per agent, which is what makes "define an agent in
/// configuration and run it" true rather than aspirational. The agent to run arrives in the input.
///
/// Hosting it as a workflow is the important part. Everything the engine guarantees applies without
/// being re-implemented: the caller is authorized before anything starts, the tool set is built for
/// that caller and bounded, step and tool-call ceilings are enforced, the run is persisted per
/// transition, journalled and checkpointed, and every capability goes through one gate. An agent
/// runtime with its own loop would have to earn all of that again, and would drift from it.
///
/// Not routable. The router picks a workflow for a request nobody named; picking *this* one would
/// leave it with no agent to run, and guessing an agent would be a guess on top of a guess.
/// </summary>
public sealed class AgentRunWorkflow : IWorkflow
{
    private readonly AgentRuntime _runtime;
    private readonly AgentRegistry _agents;

    public AgentRunWorkflow(AgentRuntime runtime, AgentRegistry agents)
    {
        _runtime = runtime;
        _agents = agents;
    }

    public WorkflowDefinition Definition { get; } = new()
    {
        Name = "agent",
        Description = "Runs a configured agent against a goal.",

        // Not routable: this workflow is meaningless without an agent named in its input.
        Routable = false,

        // Every capability any built-in or module agent might name. The engine hands the caller's
        // permitted subset to the runtime, and the agent definition narrows it again - so this is a
        // ceiling on what any agent could ask for, not a grant.
        //
        // It is a genuine limitation: an agent naming a capability absent from this set cannot use
        // it, even if the caller holds the permission. Widening it per run would mean a workflow
        // whose allow-list came from configuration, which is the one thing the allow-list exists to
        // prevent.
        RequiredCapabilities = new HashSet<string>(StringComparer.Ordinal)
        {
            "get_order_status",
            "get_customer_orders",
            "search_orders",
            "get_customer",
            "search_customers",
            "search_incidents",
            "lookup_hr_policy",

            // The workflow allow-list is the outer bound; an agent definition narrows it further.
            // ask_user has to be permitted here or an agent that asks would have its question
            // refused by the layer above it, and would fall back to guessing - which is the one
            // behaviour the tool exists to remove.
            "ask_user",

            // Same reasoning: without it here, a manager agent's delegation would be refused by
            // the workflow layer and the SubAgents allow-list below would never get a say.
            "delegate_to_agent"
        },

        RequiredPermission = Permissions.WorkflowExecute,
        Limits = new WorkflowLimits(MaxSteps: 8, MaxToolCalls: 16),
        SupportsHumanApproval = false
    };

    public async Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken)
    {
        var parsed = Parse(request.Input);

        if (!parsed.IsSuccess)
        {
            return Result<WorkflowResult>.Failure(parsed.Error!);
        }

        var (agentName, goal) = parsed.Value;

        // Resolved before running so an unknown agent is a clean refusal naming the ones that do
        // exist, rather than a run that starts and immediately fails.
        var definition = _agents.Resolve(agentName);

        if (!definition.IsSuccess)
        {
            return Result<WorkflowResult>.Failure(definition.Error!);
        }

        var run = await _runtime
            .RunAsync(agentName, goal, context, cancellationToken)
            .ConfigureAwait(false);

        if (!run.IsSuccess)
        {
            return Result<WorkflowResult>.Failure(run.Error!);
        }

        return Result<WorkflowResult>.Success(new WorkflowResult
        {
            Answer = run.Value.Answer,

            // A question suspends the run rather than ending it, the same way an approval does.
            // The answer is the requester's to give, and until they do there is nothing to report
            // but what was established on the way to asking.
            PendingQuestion = run.Value.Interrupt == AgentInterrupt.NeedsClarification
                ? new ClarificationRequest(
                    run.Value.InterruptDetail ?? "The agent needs more information.",
                    "The agent could not continue without this.")
                : null
        });
    }

    /// <summary>
    /// Reads the agent and goal from the run input.
    ///
    /// JSON when it parses, otherwise the whole input is the goal for the default agent. The second
    /// form exists so the generic runner is usable from the ordinary "start a workflow" box without
    /// making somebody hand-write JSON to try an agent.
    /// </summary>
    private static Result<(string Agent, string Goal)> Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return Error.Validation("agent.no_goal", "An agent run needs a goal.");
        }

        var trimmed = input.TrimStart();

        if (!trimmed.StartsWith('{'))
        {
            return Result<(string, string)>.Success(("data", input));
        }

        try
        {
            var request = JsonSerializer.Deserialize<AgentRunRequest>(
                trimmed, RunStateJson.Options);

            if (request is null || string.IsNullOrWhiteSpace(request.Goal))
            {
                return Error.Validation(
                    "agent.no_goal", "An agent run needs a goal.");
            }

            return Result<(string, string)>.Success(
                (string.IsNullOrWhiteSpace(request.Agent) ? "data" : request.Agent, request.Goal));
        }
        catch (JsonException)
        {
            // Input that starts with a brace but is not valid JSON is a mistake worth naming,
            // rather than being silently treated as a goal that happens to look like JSON.
            return Error.Validation(
                "agent.invalid_input",
                """Expected {"agent": "...", "goal": "..."} or plain text.""");
        }
    }
}
