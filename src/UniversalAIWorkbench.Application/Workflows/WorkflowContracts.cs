using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Workflows;

/// <summary>
/// What a workflow declares about itself before it runs.
///
/// The declaration is what makes the engine reusable: the engine enforces limits and allow-lists
/// from this metadata without knowing anything about what the workflow does. It also means a new
/// workflow is added by writing a class and registering it, with no change to the engine.
/// </summary>
public sealed record WorkflowDefinition
{
    public required string Name { get; init; }

    public required string Description { get; init; }

    /// <summary>
    /// Capabilities this workflow may use. The engine passes this to the capability layer, which
    /// refuses anything outside it - and the tool layer never even describes those tools to the
    /// model, so it cannot plan around a capability this workflow was not reviewed for.
    /// </summary>
    public required IReadOnlySet<string> RequiredCapabilities { get; init; }

    /// <summary>Permission the caller must hold to start this workflow at all.</summary>
    public string RequiredPermission { get; init; } = Permissions.WorkflowExecute;

    /// <summary>Per-workflow overrides of the platform defaults. Null means use the configured value.</summary>
    public WorkflowLimits? Limits { get; init; }

    /// <summary>True when this workflow can suspend for human approval.</summary>
    public bool SupportsHumanApproval { get; init; }
}

/// <param name="MaxSteps">Null defers to configuration; a value here may only tighten it.</param>
public sealed record WorkflowLimits(
    int? MaxSteps = null,
    int? MaxToolCalls = null,
    int? MaxAgentTurns = null,
    TimeSpan? Timeout = null);

/// <summary>Everything a workflow receives. It never reaches for ambient state.</summary>
public sealed record WorkflowRequest
{
    public required string Input { get; init; }

    public required CallerContext Caller { get; init; }

    /// <summary>Persisted execution this run belongs to, used for step and approval records.</summary>
    public required Guid ExecutionId { get; init; }

    /// <summary>Prior conversation, already bounded by the caller.</summary>
    public IReadOnlyList<string> History { get; init; } = [];
}

/// <summary>
/// The platform response contract. Carries evidence and execution metadata, never the internal
/// reasoning of any model.
/// </summary>
public sealed record WorkflowResult
{
    public required string Answer { get; init; }

    public double? Confidence { get; init; }

    public IReadOnlyList<Rag.Citation> Citations { get; init; } = [];

    /// <summary>Typed result for callers that want the analysis rather than the prose.</summary>
    public object? StructuredData { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Set when the workflow stopped to ask for approval. The action has not happened.</summary>
    public ApprovalRequest? PendingApproval { get; init; }

    public bool ApprovalRequired => PendingApproval is not null;
}

/// <summary>
/// A workflow. Implementations contain orchestration only - limits, persistence, auditing and
/// authorization are applied by the engine around them, so a workflow cannot forget to enforce
/// something by being written carelessly.
/// </summary>
public interface IWorkflow
{
    WorkflowDefinition Definition { get; }

    Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Services the engine lends to a running workflow. Narrow on purpose: a workflow records progress
/// and spends budget through here, and everything it does is therefore visible and bounded.
/// </summary>
public interface IWorkflowContext
{
    /// <summary>Tools the model may use, already bound to the caller and this workflow allow-list.</summary>
    IList<Microsoft.Extensions.AI.AITool> Tools { get; }

    /// <summary>Remaining tool calls for this run, shared across every agent in it.</summary>
    int RemainingToolCalls { get; }

    /// <summary>
    /// Records a step and consumes step budget. Returns false once the step limit is reached,
    /// which a workflow must treat as "stop and answer with what you have".
    /// </summary>
    Task<bool> BeginStepAsync(string actor, string name, CancellationToken cancellationToken);

    Task CompleteStepAsync(string summary, CancellationToken cancellationToken);

    Task FailStepAsync(string reason, CancellationToken cancellationToken);
}
