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

    /// <summary>
    /// Whether the router may choose this workflow for a request nobody named.
    ///
    /// False for anything that should only ever be started deliberately. `order-action` cancels an
    /// order: it is approval-gated, but a router that can select it will occasionally select it for
    /// a question that merely mentioned an order, and "the approval gate caught it" is not a good
    /// enough answer for work that should not have started.
    /// </summary>
    public bool Routable { get; init; } = true;

    /// <summary>
    /// Requests this workflow is the right answer to, in the words a user would use.
    ///
    /// The router shows these to the model, because label boundaries are not self-evident from a
    /// name and a description - "my login is failing" is an incident rather than research, and a
    /// small model needs to be shown that rather than told it.
    ///
    /// They live on the definition so that a module contributing a workflow contributes its routing
    /// examples with it. The alternative, a list in the router, means core has to be edited every
    /// time somebody adds a workflow - which is exactly the coupling this removes.
    /// </summary>
    public IReadOnlyList<string> RoutingExamples { get; init; } = [];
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

    /// <summary>
    /// Set when the run stopped to ask the requester something. Nothing has been decided for them.
    /// </summary>
    public Agents.ClarificationRequest? PendingQuestion { get; init; }

    public bool AnswerRequired => PendingQuestion is not null;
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

    /// <summary>
    /// Begins a step whose completion is tracked on its own handle, for a workflow that runs
    /// several steps at once.
    ///
    /// The sequential methods above keep one "current step" on the context. That is correct and
    /// simpler for a hand-written sequence, and quietly wrong under concurrency: the second step to
    /// start overwrites the first, so completing one completes the wrong row and the other stays
    /// Running for ever. Not a theoretical race - it is what the first parallel plan actually did,
    /// leaving two steps numbered 2 and one of them never finished.
    ///
    /// Returns null when the step budget is exhausted, which the caller must treat as "stop".
    /// </summary>
    Task<WorkflowStepScope?> BeginConcurrentStepAsync(
        string actor, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Runs nested work without letting it disturb the caller's current step.
    ///
    /// The context tracks one "current step", which is right for a hand-written sequence and wrong
    /// the moment a step contains work that takes steps of its own. A delegated sub-agent calls
    /// BeginStepAsync for its own work, overwriting the parent's - so the parent's later
    /// CompleteStepAsync finishes the sub-agent's row and the parent's stays Running for ever.
    ///
    /// That is not hypothetical: it is what the first delegation did, leaving
    /// "manager | Work on the goal | running" in a run that had completed.
    /// </summary>
    IDisposable IsolateCurrentStep();

    /// <summary>
    /// The run this context belongs to.
    ///
    /// Exposed because checkpointing needs it: a plan is saved against its run, and the executor
    /// receives the context rather than the request. It is read-only and identifies work that is
    /// already authorized - nothing is granted by knowing it.
    /// </summary>
    Guid ExecutionId { get; }
}

/// <summary>
/// One running step, identified independently of any others in flight.
/// </summary>
public sealed class WorkflowStepScope
{
    private readonly IWorkflowStateStore _store;
    private readonly IRunJournal _journal;
    private readonly Guid _executionId;
    private readonly Guid _stepId;
    private readonly string _name;
    private readonly int _sequence;

    /// <summary>
    /// The token ledger reading when this step began.
    ///
    /// Held per scope rather than per context, which is the whole reason this type exists. Two
    /// steps running at once each measure the window between their own two readings; sharing one
    /// reading would have both claim everything the run spent in that period.
    /// </summary>
    private readonly RunTokenReading _start;

    public WorkflowStepScope(
        IWorkflowStateStore store,
        IRunJournal journal,
        Guid executionId,
        Guid stepId,
        string name,
        int sequence)
    {
        _store = store;
        _journal = journal;
        _executionId = executionId;
        _stepId = stepId;
        _name = name;
        _sequence = sequence;
        _start = AmbientRunTokens.Current?.Read() ?? default;
    }

    public Task CompleteAsync(string summary, CancellationToken cancellationToken) =>
        FinishAsync("completed", summary, cancellationToken);

    public Task FailAsync(string reason, CancellationToken cancellationToken) =>
        FinishAsync("failed", reason, cancellationToken);

    private async Task FinishAsync(
        string status, string summary, CancellationToken cancellationToken)
    {
        var (input, output) = _start.Since(AmbientRunTokens.Current?.Read() ?? default);

        await _store
            .CompleteStepAsync(_stepId, status, summary, cancellationToken, input, output)
            .ConfigureAwait(false);

        await _journal
            .AppendAsync(
                _executionId,
                status == "completed"
                    ? Domain.Entities.RunEventType.StepCompleted
                    : Domain.Entities.RunEventType.StepFailed,
                cancellationToken,
                _name,
                new { sequence = _sequence, inputTokens = input, outputTokens = output })
            .ConfigureAwait(false);
    }
}
