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
    private readonly Guid _executionId;
    private readonly int _maxSteps;
    private readonly int _maxToolCalls;
    private readonly ILogger _logger;

    private Guid? _currentStepId;

    /// <summary>
    /// Serialises step registration. Not the step itself - two steps still run at once - only the
    /// moment they take a sequence number and a row.
    /// </summary>
    private readonly SemaphoreSlim _stepGate = new(1, 1);

    public WorkflowContext(
        WorkflowToolSet toolSet,
        IWorkflowStateStore stateStore,
        Guid executionId,
        int maxSteps,
        int maxToolCalls,
        ILogger logger)
    {
        _toolSet = toolSet;
        _stateStore = stateStore;
        _executionId = executionId;
        _maxSteps = maxSteps;
        _maxToolCalls = maxToolCalls;
        _logger = logger;
    }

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

        _currentStepId = await _stateStore
            .BeginStepAsync(_executionId, StepCount, actor, name, cancellationToken)
            .ConfigureAwait(false);

        return true;
    }

    public Task CompleteStepAsync(string summary, CancellationToken cancellationToken) =>
        _currentStepId is { } id
            ? _stateStore.CompleteStepAsync(id, "completed", summary, cancellationToken)
            : Task.CompletedTask;

    public Task FailStepAsync(string reason, CancellationToken cancellationToken) =>
        _currentStepId is { } id
            ? _stateStore.CompleteStepAsync(id, "failed", reason, cancellationToken)
            : Task.CompletedTask;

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

            return new WorkflowStepScope(_stateStore, stepId);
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
        CancellationToken cancellationToken);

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

    Task MarkWaitingForApprovalAsync(Guid executionId, CancellationToken cancellationToken);

    Task<Guid> BeginStepAsync(
        Guid executionId, int sequence, string actor, string name, CancellationToken cancellationToken);

    Task CompleteStepAsync(Guid stepId, string status, string summary, CancellationToken cancellationToken);
}
