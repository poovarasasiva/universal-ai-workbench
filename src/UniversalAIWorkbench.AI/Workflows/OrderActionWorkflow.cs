using System.Text.Json;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Structured;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Workflows;

/// <summary>
/// Performs a requested change to an order, pausing for human approval before anything happens.
///
/// The model's only job here is to turn a sentence into a structured intent. It does not decide
/// whether the action is permitted, and it does not perform it: the capability layer authorises,
/// a human approves the specific arguments, and deterministic code executes. Separating "work out
/// what was asked" from "decide whether to do it" is what makes the model's unreliability
/// survivable on a destructive path.
///
/// Run twice in the normal case: once to request approval and suspend, once after a decision. The
/// second run finds the recorded grant and proceeds - approval state lives in the database, not in
/// the memory of whichever process handled the first request.
/// </summary>
public sealed class OrderActionWorkflow : IWorkflow
{
    private readonly CapabilityInvoker _invoker;
    private readonly StructuredOutputService _structured;
    private readonly Agents.WorkbenchAgents _agents;
    private readonly ILogger<OrderActionWorkflow> _logger;

    public OrderActionWorkflow(
        CapabilityInvoker invoker,
        StructuredOutputService structured,
        Agents.WorkbenchAgents agents,
        ILogger<OrderActionWorkflow> logger)
    {
        _invoker = invoker;
        _structured = structured;
        _agents = agents;
        _logger = logger;
    }

    public WorkflowDefinition Definition { get; } = new()
    {
        Name = "order-action",

        // Not routable. It cancels an order. The approval gate would catch a wrong routing, but a
        // router that can select this will eventually select it for a question that merely
        // mentioned an order - and "the gate caught it" is not a good enough answer for work that
        // should never have started. Started deliberately or not at all.
        Routable = false,
        Description = "Performs a requested change to an order, such as cancelling it, after human approval.",
        RequiredCapabilities = new HashSet<string>(StringComparer.Ordinal)
        {
            "get_order_status",
            "cancel_order"
        },
        RequiredPermission = Permissions.OrderWrite,
        Limits = new WorkflowLimits(MaxSteps: 4, MaxToolCalls: 6),
        SupportsHumanApproval = true
    };

    public async Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken)
    {
        if (!await context.BeginStepAsync("Orchestrator", "Determine requested action", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        var intent = await _structured
            .GenerateAsync<OrderActionIntent>(
                _agents.AnalysisClient(),
                [
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.System,
                        """
                        Extract the requested order action from the message.

                        Only report an action that was actually asked for. If the message does not
                        clearly request a cancellation of a specific order, set action to "none".
                        Never invent an order code.

                        For reason, copy the justification the user actually gave, in their own
                        words. Do not substitute a generic phrase. A person approving this action
                        reads that reason to decide, so a vague one makes the decision worse.
                        If the user gave no reason, leave it empty rather than inventing one.

                        Example: "cancel ORD-1003, the customer ordered the wrong part number"
                        -> action "cancel", orderCode "ORD-1003",
                           reason "the customer ordered the wrong part number"
                        """),
                    new Microsoft.Extensions.AI.ChatMessage(
                        Microsoft.Extensions.AI.ChatRole.User, request.Input)
                ],
                cancellationToken)
            .ConfigureAwait(false);

        if (!intent.IsSuccess)
        {
            await context.FailStepAsync(intent.Error!.Message, cancellationToken);
            return Result<WorkflowResult>.Failure(intent.Error!);
        }

        if (!string.Equals(intent.Value.Action, "cancel", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(intent.Value.OrderCode))
        {
            // Refusing an unclear destructive request is the correct outcome. Guessing what was
            // meant is how the wrong order gets cancelled.
            await context.CompleteStepAsync("No actionable order change was identified.", cancellationToken);

            return Result<WorkflowResult>.Success(new WorkflowResult
            {
                Answer =
                    "I could not identify a specific order change to make. Say which order code "
                    + "to cancel, and why.",
                Confidence = 0
            });
        }

        await context.CompleteStepAsync(
            $"Identified a cancellation request for {intent.Value.OrderCode}.", cancellationToken);

        if (!await context.BeginStepAsync("CapabilityInvoker", "Cancel order", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        var arguments = JsonSerializer.SerializeToElement(
            new Dictionary<string, string>
            {
                ["orderCode"] = intent.Value.OrderCode,
                ["reason"] = string.IsNullOrWhiteSpace(intent.Value.Reason)
                    ? "Requested by the user."
                    : intent.Value.Reason
            },
            CapabilityJson.Options);

        var invocation = await _invoker
            .InvokeAsync(
                "cancel_order",
                arguments,
                request.Caller,
                new CapabilityInvocationContext(
                    WorkflowId: request.ExecutionId.ToString(),
                    AllowedCapabilities: Definition.RequiredCapabilities,
                    WorkflowExecutionId: request.ExecutionId,
                    // The rationale travels to the approver as the model's own claim about why,
                    // presented as unverified rather than as the platform vouching for it.
                    Rationale: intent.Value.Reason),
                cancellationToken)
            .ConfigureAwait(false);

        if (!invocation.IsSuccess)
        {
            await context.FailStepAsync(invocation.Error!.Message, cancellationToken);
            return Result<WorkflowResult>.Failure(invocation.Error!);
        }

        if (invocation.Value.RequiresApproval)
        {
            _logger.LogInformation(
                "Run {ExecutionId} suspended awaiting approval {ApprovalId}.",
                request.ExecutionId, invocation.Value.Approval!.ApprovalId);

            await context.CompleteStepAsync("Awaiting human approval; nothing has been changed.", cancellationToken);

            return Result<WorkflowResult>.Success(new WorkflowResult
            {
                // Worded so the user is not left thinking the action happened. A model summarising
                // this freely is exactly where "I have cancelled your order" gets said about an
                // order that is still active.
                Answer =
                    $"Cancelling order {intent.Value.OrderCode} needs approval from an authorised "
                    + "person before it can happen. **Nothing has been changed yet.**",
                PendingApproval = invocation.Value.Approval
            });
        }

        await context.CompleteStepAsync($"Order {intent.Value.OrderCode} cancelled.", cancellationToken);

        return Result<WorkflowResult>.Success(new WorkflowResult
        {
            Answer = invocation.Value.Output!.Summary,
            StructuredData = invocation.Value.Output.Data,
            Confidence = 1.0
        });
    }
}

/// <summary>Structured intent extracted from the request.</summary>
public sealed class OrderActionIntent
{
    /// <summary>"cancel", or "none" when no clear action was requested.</summary>
    [System.ComponentModel.Description("The requested action: cancel, or none.")]
    [System.ComponentModel.DataAnnotations.Required]
    public string Action { get; set; } = "none";

    [System.ComponentModel.Description("The order code, exactly as written in the message. Empty if absent.")]
    public string OrderCode { get; set; } = string.Empty;

    [System.ComponentModel.Description("The stated reason for the action, if any.")]
    public string Reason { get; set; } = string.Empty;
}
