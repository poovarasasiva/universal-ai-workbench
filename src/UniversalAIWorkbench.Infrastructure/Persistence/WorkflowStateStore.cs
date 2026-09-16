using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Application.Capabilities.Business;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

public sealed class IncidentReadStore : IIncidentReadStore
{
    private readonly WorkbenchDbContext _db;

    public IncidentReadStore(WorkbenchDbContext db) => _db = db;

    public async Task<IReadOnlyList<IncidentView>> SearchAsync(
        string tenantId,
        string? customerCode,
        string? customerName,
        string? component,
        DateTimeOffset? since,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = _db.Incidents
            .AsNoTracking()
            .Where(incident => incident.TenantId == tenantId);

        if (customerCode is not null)
        {
            query = query.Where(incident => incident.Customer!.Code == customerCode);
        }

        if (customerName is not null)
        {
            query = query.Where(incident => EF.Functions.ILike(incident.Customer!.Name, $"%{customerName}%"));
        }

        if (component is not null)
        {
            query = query.Where(incident => EF.Functions.ILike(incident.Component!, $"%{component}%"));
        }

        if (since is { } from)
        {
            query = query.Where(incident => incident.DetectedAt >= from);
        }

        return await query
            .OrderByDescending(incident => incident.DetectedAt)
            .Take(limit)
            .Select(incident => new IncidentView(
                incident.Code,
                incident.Title,
                incident.Description,
                incident.Severity.ToString(),
                incident.Status.ToString(),
                incident.Component,
                incident.Customer == null ? null : incident.Customer.Name,
                incident.DetectedAt,
                incident.ResolvedAt,
                incident.RootCause,
                incident.Resolution))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}

/// <summary>
/// Durable workflow state.
///
/// Each transition uses its own short-lived context from the factory. A workflow run is long and
/// spans many awaits; holding one scoped DbContext across it would keep a pooled connection tied
/// up for minutes while a model thinks, and would make the tracker accumulate entities for the
/// whole run.
/// </summary>
public sealed class WorkflowStateStore : IWorkflowStateStore
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;

    public WorkflowStateStore(IDbContextFactory<WorkbenchDbContext> factory) => _factory = factory;

    public async Task<Guid> CreateAsync(
        string tenantId,
        string workflowName,
        string correlationId,
        string requestedBy,
        string input,
        CancellationToken cancellationToken,
        IEnumerable<string>? requestedByRoles = null)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var execution = new WorkflowExecution
        {
            TenantId = tenantId,
            WorkflowName = workflowName,
            CorrelationId = correlationId,
            RequestedBy = requestedBy,
            Input = input,
            // Roles, not permissions: a run that resumes after a restart is authorised by what the
            // role grants now, so revoking one takes effect on work already in flight.
            RequestedByRoles = requestedByRoles is null ? null : string.Join(',', requestedByRoles),
            Status = WorkflowStatus.Pending
        };

        db.WorkflowExecutions.Add(execution);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return execution.Id;
    }

    public Task MarkRunningAsync(Guid executionId, CancellationToken cancellationToken) =>
        UpdateAsync(executionId, execution =>
        {
            execution.Status = WorkflowStatus.Running;
            execution.StartedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);

    public Task MarkCompletedAsync(
        Guid executionId,
        string result,
        int stepCount,
        int toolCallCount,
        CancellationToken cancellationToken,
        long? inputTokens = null,
        long? outputTokens = null) =>
        UpdateAsync(executionId, execution =>
        {
            execution.Status = WorkflowStatus.Completed;
            execution.Result = result;

            // The larger of what this attempt did and what the run already showed. A resumed run's
            // context counts only the steps of that attempt, so assigning it directly would report
            // a run that survived a restart as having done less work than its own step rows show.
            execution.StepCount = Math.Max(execution.StepCount, stepCount);
            execution.ToolCallCount = Math.Max(execution.ToolCallCount, toolCallCount);

            // Left alone when the provider reported nothing, rather than written as zero. A run
            // whose cost is unknown and a run that cost nothing are different facts, and only one
            // of them is ever true of a run that called a model.
            execution.InputTokens = inputTokens;
            execution.OutputTokens = outputTokens;

            execution.CompletedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);

    public Task RecordProvenanceAsync(
        Guid executionId, string provenanceJson, CancellationToken cancellationToken) =>
        UpdateAsync(executionId, execution => execution.Provenance = provenanceJson, cancellationToken);

    public Task MarkFailedAsync(
        Guid executionId,
        string error,
        CancellationToken cancellationToken,
        WorkflowStopReason reason = WorkflowStopReason.Fault) =>
        UpdateAsync(executionId, execution =>
        {
            execution.Status = WorkflowStatus.Failed;
            // A safe message only. Internal detail belongs in the logs, not in a row that an API
            // response is built from.
            execution.Error = error;
            execution.StopReason = reason;
            execution.CompletedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);

    /// <summary>
    /// Cancelled by whoever started it. Distinct from an approver rejecting it - see
    /// <see cref="WorkflowStopReason"/>.
    /// </summary>
    public Task MarkCancelledAsync(Guid executionId, CancellationToken cancellationToken) =>
        UpdateAsync(executionId, execution =>
        {
            // A paused run is stopped on purpose and keeps its place. Overwriting that with
            // Cancelled would turn "pause this for an hour" into "lose this", because pausing a
            // running worker cancels its token and arrives here looking like a cancellation.
            if (execution.Status == WorkflowStatus.Paused)
            {
                return;
            }

            execution.Status = WorkflowStatus.Cancelled;
            execution.StopReason = WorkflowStopReason.Requester;
            execution.CompletedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);

    public async Task<bool> TryPauseAsync(Guid executionId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var execution = await db.WorkflowExecutions
            .FirstOrDefaultAsync(record => record.Id == executionId, cancellationToken)
            .ConfigureAwait(false);

        // Only a run that has somewhere to carry on to. Pausing something finished is a no-op the
        // caller is told about rather than an error, and pausing a run awaiting approval would be
        // two different kinds of waiting on one row.
        if (execution is null
            || execution.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
        {
            return false;
        }

        execution.Status = WorkflowStatus.Paused;

        // The claim is released with the status. A paused row still holding a lease would be
        // unclaimable by anyone until the lease expired, even after being resumed.
        execution.ClaimedBy = null;
        execution.LeaseExpiresAt = null;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> TryResumeAsync(Guid executionId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var execution = await db.WorkflowExecutions
            .FirstOrDefaultAsync(record => record.Id == executionId, cancellationToken)
            .ConfigureAwait(false);

        if (execution is null || execution.Status != WorkflowStatus.Paused)
        {
            return false;
        }

        execution.Status = WorkflowStatus.Pending;
        execution.ClaimedBy = null;
        execution.LeaseExpiresAt = null;

        // Attempts is deliberately left alone. A resume is not a retry: the run stopped because
        // somebody asked, not because it failed, and spending one of its bounded attempts on that
        // would let repeated pausing exhaust a run that never went wrong.

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<WorkflowStatus?> StatusAsync(Guid executionId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Tenant filter left on: a run id from another tenant is simply not found.
        return await db.WorkflowExecutions
            .Where(record => record.Id == executionId)
            .Select(record => (WorkflowStatus?)record.Status)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task MarkWaitingForApprovalAsync(Guid executionId, CancellationToken cancellationToken) =>
        UpdateAsync(executionId, execution => execution.Status = WorkflowStatus.WaitingForApproval,
            cancellationToken);

    /// <summary>
    /// Suspends the run with a question for the person who started it.
    ///
    /// The question is stored on the run rather than in a queue of its own, because only the
    /// requester can answer it: it belongs to their run in a way an approval, which is somebody
    /// else's to decide, does not.
    /// </summary>
    public Task MarkWaitingForInputAsync(
        Guid executionId, string question, CancellationToken cancellationToken) =>
        UpdateAsync(
            executionId,
            execution =>
            {
                execution.Status = WorkflowStatus.WaitingForInput;
                execution.PendingQuestion = question;
                execution.QuestionAskedAt = DateTimeOffset.UtcNow;
            },
            cancellationToken);

    /// <summary>
    /// Records a step, numbering it from what is already persisted rather than from the caller's
    /// counter.
    ///
    /// A run that suspends for approval and resumes executes twice, and an in-memory counter
    /// restarts at 1 on the second pass - producing two step 1 records and an ambiguous timeline.
    /// Deriving the sequence from the database makes the history read correctly across a resume,
    /// which is exactly the case where someone is most likely to be reading it.
    /// </summary>
    public async Task<Guid> BeginStepAsync(
        Guid executionId, int sequence, string actor, string name, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var lastSequence = await db.WorkflowSteps
            .Where(record => record.WorkflowExecutionId == executionId)
            .MaxAsync(record => (int?)record.Sequence, cancellationToken)
            .ConfigureAwait(false) ?? 0;

        var step = new WorkflowStep
        {
            WorkflowExecutionId = executionId,
            Sequence = lastSequence + 1,
            Actor = actor,
            Name = name,
            Status = "running"
        };

        db.WorkflowSteps.Add(step);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return step.Id;
    }

    public async Task CompleteStepAsync(
        Guid stepId,
        string status,
        string summary,
        CancellationToken cancellationToken,
        long? inputTokens = null,
        long? outputTokens = null)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var step = await db.WorkflowSteps
            .FirstOrDefaultAsync(record => record.Id == stepId, cancellationToken).ConfigureAwait(false);

        if (step is null)
        {
            return;
        }

        step.Status = status;
        step.Summary = Truncate(summary, 2048);
        step.CompletedAt = DateTimeOffset.UtcNow;
        step.DurationMs = (long)(step.CompletedAt.Value - step.StartedAt).TotalMilliseconds;

        // Null when no model call during this step reported usage. Recorded as null rather than
        // zero so a step whose cost nobody measured is not filed as a step that cost nothing.
        step.InputTokens = inputTokens;
        step.OutputTokens = outputTokens;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task UpdateAsync(
        Guid executionId, Action<WorkflowExecution> mutate, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var execution = await db.WorkflowExecutions
            .FirstOrDefaultAsync(record => record.Id == executionId, cancellationToken).ConfigureAwait(false);

        if (execution is null)
        {
            return;
        }

        mutate(execution);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
