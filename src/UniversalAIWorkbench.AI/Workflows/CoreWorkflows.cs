using Microsoft.Extensions.AI;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.AI.Prompts;
using UniversalAIWorkbench.AI.Rag;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.AI.Workflows;

/// <summary>
/// Plain assistant with no tools and no retrieval.
///
/// Included as a real workflow rather than a special case so that routing always lands somewhere,
/// and so the engine limits, persistence and step records apply uniformly. It declares no
/// capabilities, which means the tool layer builds it an empty tool set - a request routed here by
/// mistake can read nothing.
/// </summary>
public sealed class GeneralAssistantWorkflow : IWorkflow
{
    private readonly WorkbenchAgents _agents;

    public GeneralAssistantWorkflow(WorkbenchAgents agents) => _agents = agents;

    public WorkflowDefinition Definition { get; } = new()
    {
        Name = "general-assistant",
        RoutingExamples =
        [
            "Thanks, that is helpful",
            "What can you help me with?"
        ],
        Description = "Answers a general question without tools or retrieval.",
        RequiredCapabilities = new HashSet<string>(StringComparer.Ordinal),
        Limits = new WorkflowLimits(MaxSteps: 2, MaxToolCalls: 0)
    };

    public async Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken)
    {
        if (!await context.BeginStepAsync("Assistant", "Answer question", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        var response = await _agents.AnalysisClient()
            .GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, SystemPrompts.GeneralAssistant),
                    new ChatMessage(ChatRole.User, request.Input)
                ],
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var answer = response.Text;

        if (string.IsNullOrWhiteSpace(answer))
        {
            await context.FailStepAsync("The model returned no content.", cancellationToken);
            return Error.Dependency("workflow.empty_completion", "The model returned no content.");
        }

        await context.CompleteStepAsync("Answered.", cancellationToken);

        return Result<WorkflowResult>.Success(new WorkflowResult { Answer = answer });
    }
}

/// <summary>
/// Answers strictly from indexed knowledge, with citations.
///
/// Thin by design: the grounding, citation validation and refusal behaviour already live in
/// <see cref="GroundedAnswerService"/>, which the chat surface uses too. Reimplementing any of it
/// here would create a second path that could drift from the first.
/// </summary>
public sealed class KnowledgeRagWorkflow : IWorkflow
{
    private readonly GroundedAnswerService _answering;

    public KnowledgeRagWorkflow(GroundedAnswerService answering) => _answering = answering;

    public WorkflowDefinition Definition { get; } = new()
    {
        Name = "knowledge-rag",
        RoutingExamples =
        [
            "What is our certificate rotation policy?",
            "What does the runbook say about failed deployments?"
        ],
        Description = "Answers a question from indexed policies and documentation, with citations.",
        RequiredCapabilities = new HashSet<string>(StringComparer.Ordinal),
        RequiredPermission = Domain.Security.Permissions.KnowledgeRead,
        Limits = new WorkflowLimits(MaxSteps: 2, MaxToolCalls: 0)
    };

    public async Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken)
    {
        if (!await context.BeginStepAsync("ResearchAgent", "Retrieve and answer", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        var result = await _answering
            .AnswerAsync(request.Input, request.Caller, cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            await context.FailStepAsync(result.Error!.Message, cancellationToken);
            return Result<WorkflowResult>.Failure(result.Error!);
        }

        await context.CompleteStepAsync(
            result.Value.Grounded
                ? $"Answered from {result.Value.Citations.Count} source(s)."
                : "No supporting evidence was found.",
            cancellationToken);

        return Result<WorkflowResult>.Success(new WorkflowResult
        {
            Answer = result.Value.Answer,
            Citations = result.Value.Citations,
            Warnings = result.Value.Warnings,
            // Grounding is a property of the evidence, not a model self-report, so it is the
            // honest thing to surface as confidence here.
            Confidence = result.Value.Grounded ? 0.8 : 0.0
        });
    }
}

/// <summary>
/// Answers questions about orders and shipments using business data tools.
///
/// Single-agent on purpose. The work is "call the right tool and report what it said" - there is
/// no second perspective for another agent to contribute, and adding one would only add a round
/// trip and a chance to embellish.
/// </summary>
public sealed class OrderStatusWorkflow : IWorkflow
{
    private readonly WorkbenchAgents _factory;
    private readonly AgentRegistry _agents;

    public OrderStatusWorkflow(WorkbenchAgents factory, AgentRegistry agents)
    {
        _factory = factory;
        _agents = agents;
    }

    public WorkflowDefinition Definition { get; } = new()
    {
        Name = "order-status",
        RoutingExamples =
        [
            "Where is my package?",
            "What is the status of ORD-1001?",
            "Tell me about customer CUST-1002",
            "Which orders have not been delivered yet?"
        ],
        Description = "Answers questions about orders, shipments, delivery estimates and customers.",
        RequiredCapabilities = new HashSet<string>(StringComparer.Ordinal)
        {
            "get_order_status",
            "get_customer_orders",
            "get_customer",
            "search_customers"
        },
        RequiredPermission = Domain.Security.Permissions.OrderRead,
        Limits = new WorkflowLimits(MaxSteps: 3, MaxToolCalls: 8)
    };

    public async Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken)
    {
        if (!await context.BeginStepAsync("DataAgent", "Look up order data", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        // Resolved through the registry rather than built from a prompt constant, so a deployment
        // can redefine what "data" means without a build - and so there is exactly one place the
        // data agent's instructions live.
        var definition = _agents.Resolve("data");

        if (!definition.IsSuccess)
        {
            await context.FailStepAsync(definition.Error!.Message, cancellationToken);
            return Result<WorkflowResult>.Failure(definition.Error);
        }

        var agent = _factory.CreateFrom(definition.Value, context.Tools);

        if (!agent.IsSuccess)
        {
            await context.FailStepAsync(agent.Error!.Message, cancellationToken);
            return Result<WorkflowResult>.Failure(agent.Error);
        }

        var response = await agent.Value
            .RunAsync(request.Input, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var answer = response.Text;

        if (string.IsNullOrWhiteSpace(answer))
        {
            await context.FailStepAsync("The agent produced no answer.", cancellationToken);
            return Error.Dependency("workflow.empty_completion", "No answer was produced.");
        }

        var used = Definition.Limits!.MaxToolCalls!.Value - context.RemainingToolCalls;
        await context.CompleteStepAsync($"Answered using {used} tool call(s).", cancellationToken);

        return Result<WorkflowResult>.Success(new WorkflowResult
        {
            Answer = answer,
            // No tool call means nothing was actually looked up, so the answer is unverified
            // regardless of how assured it sounds.
            Warnings = used == 0
                ? ["No data tool was used; this answer is not backed by system data."]
                : []
        });
    }
}
