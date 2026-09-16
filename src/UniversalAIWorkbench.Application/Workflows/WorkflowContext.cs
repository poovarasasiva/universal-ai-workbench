using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Security;

using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Application.Workflows;

/// <summary>
/// Builds the tool set for one workflow run.
///
/// Exists so the Application layer can obtain tools without referencing the AI project, keeping
/// the dependency pointing inward. The AI project supplies the implementation.
/// </summary>
public abstract class CapabilityToolProvider
{
    public abstract WorkflowToolSet CreateFor(
        CallerContext caller, WorkflowDefinition definition, Guid executionId, int maxToolCalls);
}

/// <param name="Remaining">Live count of tool calls left; decreases as the run proceeds.</param>
public sealed record WorkflowToolSet(IList<AITool> Tools, Func<int> Remaining);

/// <summary>
/// Tracks and bounds one run. Step budget is enforced here rather than trusted to the workflow,
/// and every step is persisted as it happens so a run that dies mid-flight leaves a readable trail
/// rather than a gap.
/// </summary>
internal sealed class WorkflowContext : IWorkflowContext
{
    private readonly WorkflowToolSet _toolSet;
    private readonly IWorkflowStateStore _stateStore;
    private readonly IRunJournal _journal;
    private readonly Guid _executionId;
    private readonly int _maxSteps;
    private readonly int _maxToolCalls;
    private readonly ILogger _logger;

    private Guid? _currentStepId;
    private RunTokenReading _currentStepStart;

    /// <summary>
    /// Serialises step registration. Not the step itself - two steps still run at once - only the
    /// moment they take a sequence number and a row.
    /// </summary>
    private readonly SemaphoreSlim _stepGate = new(1, 1);

    public WorkflowContext(
        WorkflowToolSet toolSet,
        IWorkflowStateStore stateStore,
        IRunJournal journal,
        Guid executionId,
        int maxSteps,
        int maxToolCalls,
        ILogger logger)
    {
        _toolSet = toolSet;
        _stateStore = stateStore;
        _journal = journal;
        _executionId = executionId;
        _maxSteps = maxSteps;
        _maxToolCalls = maxToolCalls;
        _logger = logger;
    }

    public Guid ExecutionId => _executionId;

    public IList<AITool> Tools => _toolSet.Tools;

    public int RemainingToolCalls => _toolSet.Remaining();

    public int StepCount { get; private set; }

    /// <summary>
    /// Tool calls consumed so far, derived from the budget rather than counted separately - one
    /// counter cannot disagree with the budget it is supposed to describe.
    /// </summary>
    public int ToolCallCount => _maxToolCalls - _toolSet.Remaining();

    public async Task<bool> BeginStepAsync(string actor, string name, CancellationToken cancellationToken)
    {
        if (StepCount >= _maxSteps)
        {
            // Refused rather than thrown: the correct behaviour at the step ceiling is for the
            // workflow to answer with what it already has, not to abort and lose the work done.
            _logger.LogWarning(
                "Workflow {ExecutionId} reached its {MaxSteps}-step limit; refusing step '{Step}'.",
                _executionId, _maxSteps, name);

            return false;
        }

        StepCount++;

        // Read before the step runs. A step's cost is the difference between two readings, which
        // means no model call site needs to know which step it is inside - and none reliably does,
        // since one step can make several round trips through a tool-calling conversation.
        _currentStepStart = Ledger.Read();

        _currentStepId = await _stateStore
            .BeginStepAsync(_executionId, StepCount, actor, name, cancellationToken)
            .ConfigureAwait(false);

        // Journalled here, not by the workflow. Every workflow already calls BeginStepAsync, so
        // they all gain a history without being edited - and a workflow written tomorrow cannot
        // forget to record itself.
        await _journal
            .AppendAsync(_executionId, RunEventType.StepStarted, cancellationToken,
                name, new { actor, sequence = StepCount })
            .ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Saves the current step and restores it when disposed, so nested work cannot claim it.
    /// </summary>
    public IDisposable IsolateCurrentStep() => new StepIsolation(this);

    private sealed class StepIsolation : IDisposable
    {
        private readonly WorkflowContext _context;
        private readonly Guid? _step;
        private readonly RunTokenReading _start;
        private bool _disposed;

        public StepIsolation(WorkflowContext context)
        {
            _context = context;
            _step = context._currentStepId;
            _start = context._currentStepStart;

            // Cleared, not just remembered. Nested work that finishes a step it never began would
            // otherwise complete the caller's row on its way past.
            context._currentStepId = null;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _context._currentStepId = _step;
            _context._currentStepStart = _start;
            _disposed = true;
        }
    }

    public Task CompleteStepAsync(string summary, CancellationToken cancellationToken) =>
        FinishStepAsync("completed", summary, cancellationToken);

    public Task FailStepAsync(string reason, CancellationToken cancellationToken) =>
        FinishStepAsync("failed", reason, cancellationToken);

    private async Task FinishStepAsync(
        string status, string summary, CancellationToken cancellationToken)
    {
        if (_currentStepId is not { } id)
        {
            return;
        }

        var (input, output) = _currentStepStart.Since(Ledger.Read());

        await _stateStore
            .CompleteStepAsync(id, status, summary, cancellationToken, input, output)
            .ConfigureAwait(false);

        // Counts and a status, never the summary's subject matter beyond what a step name already
        // says. The journal holds no payloads.
        await _journal
            .AppendAsync(
                _executionId,
                status == "completed" ? RunEventType.StepCompleted : RunEventType.StepFailed,
                cancellationToken,
                metadata: new { sequence = StepCount, inputTokens = input, outputTokens = output })
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The run's ledger, or an empty one outside a run.
    ///
    /// An empty stand-in rather than a null check at every use: it reads the same, and a step that
    /// saw no reported usage records null either way.
    /// </summary>
    private static RunTokenLedger Ledger => AmbientRunTokens.Current ?? Empty;

    private static readonly RunTokenLedger Empty = new();

    public async Task<WorkflowStepScope?> BeginConcurrentStepAsync(
        string actor, string name, CancellationToken cancellationToken)
    {
        // Only the recording is serialised, not the work. The store derives a step's sequence from
        // the highest already stored, so two concurrent starts would read the same number and both
        // claim it - which is exactly what happened: two steps numbered 2, one of them never
        // completed. Holding the gate across one short database write costs nothing and makes the
        // numbering mean something.
        await _stepGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (StepCount >= _maxSteps)
            {
                _logger.LogWarning(
                    "Workflow {ExecutionId} reached its {MaxSteps}-step limit; refusing step '{Step}'.",
                    _executionId, _maxSteps, name);

                return null;
            }

            StepCount++;

            var stepId = await _stateStore
                .BeginStepAsync(_executionId, StepCount, actor, name, cancellationToken)
                .ConfigureAwait(false);

            await _journal
                .AppendAsync(_executionId, RunEventType.StepStarted, cancellationToken,
                    name, new { actor, sequence = StepCount })
                .ConfigureAwait(false);

            return new WorkflowStepScope(
                _stateStore, _journal, _executionId, stepId, name, StepCount);
        }
        finally
        {
            _stepGate.Release();
        }
    }
}

/// <summary>Durable workflow state. Implemented over PostgreSQL in Infrastructure.</summary>
public interface IWorkflowStateStore
{
    Task<Guid> CreateAsync(
        string tenantId,
        string workflowName,
        string correlationId,
        string requestedBy,
        string input,
        CancellationToken cancellationToken,
        IEnumerable<string>? requestedByRoles = null);

    Task MarkRunningAsync(Guid executionId, CancellationToken cancellationToken);

    Task MarkCompletedAsync(
        Guid executionId,
        string result,
        int stepCount,
        int toolCallCount,
        CancellationToken cancellationToken,
        long? inputTokens = null,
        long? outputTokens = null);

    /// <summary>
    /// Records what produced this run: agents, instruction hashes, models, embedding version.
    ///
    /// Separate from the completion call because provenance is just as worth having on a run that
    /// failed - arguably more, since "which prompt was it running?" is the first question about a
    /// bad answer. Called from a finally block, so it survives every exit path.
    /// </summary>
    Task RecordProvenanceAsync(Guid executionId, string provenanceJson, CancellationToken cancellationToken);

    /// <param name="reason">
    /// Why it stopped. Defaults to Fault, which is what most failures are; a timeout passes
    /// Timeout so a run that ran out of time is not later mistaken for one that threw.
    /// </param>
    Task MarkFailedAsync(
        Guid executionId,
        string error,
        CancellationToken cancellationToken,
        WorkflowStopReason reason = WorkflowStopReason.Fault);

    Task MarkCancelledAsync(Guid executionId, CancellationToken cancellationToken);

    /// <summary>
    /// Marks a run paused, if it is in a state that can be.
    ///
    /// Returns false rather than throwing for a run that has already finished - pausing something
    /// that is over is a no-op a caller can be told about, not an error.
    /// </summary>
    Task<bool> TryPauseAsync(Guid executionId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns a paused run to the queue.
    ///
    /// Clears the claim and the lease as well as the status. A resumed row still carrying a dead
    /// worker's claim would wait out a whole lease before anybody picked it up, which looks
    /// exactly like resume not working.
    /// </summary>
    Task<bool> TryResumeAsync(Guid executionId, CancellationToken cancellationToken);

    /// <summary>The run's current status, or null when there is no such run for this tenant.</summary>
    Task<WorkflowStatus?> StatusAsync(Guid executionId, CancellationToken cancellationToken);

    Task MarkWaitingForApprovalAsync(Guid executionId, CancellationToken cancellationToken);

    /// <summary>Suspends the run with a question only the requester can answer.</summary>
    Task MarkWaitingForInputAsync(
        Guid executionId, string question, CancellationToken cancellationToken);

    Task<Guid> BeginStepAsync(
        Guid executionId, int sequence, string actor, string name, CancellationToken cancellationToken);

    Task CompleteStepAsync(
        Guid stepId,
        string status,
        string summary,
        CancellationToken cancellationToken,
        long? inputTokens = null,
        long? outputTokens = null);
}
