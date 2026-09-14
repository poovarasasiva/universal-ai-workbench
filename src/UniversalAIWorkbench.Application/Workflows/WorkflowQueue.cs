using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Workflows;

/// <summary>A run claimed for execution, with everything needed to run it.</summary>
public sealed record ClaimedRun(
    Guid ExecutionId,
    string WorkflowName,
    string Input,
    CallerContext Caller,
    int Attempts);

/// <summary>
/// The durable work queue.
///
/// The queue is the table. A run is accepted by writing a row, and that row is the only record
/// that matters - so a restart loses nothing that was already accepted, and a second instance can
/// pick up work the first never got to.
///
/// Claiming rather than locking. A lock held by a process that died is held forever; a lease
/// expires. A worker takes a run by writing its own identity and an expiry, renews that expiry
/// while it works, and releases it on a clean shutdown so the next instance does not have to wait
/// the lease out.
/// </summary>
public interface IWorkflowQueue
{
    /// <summary>
    /// Takes the oldest runnable row, or null when there is nothing to do.
    ///
    /// Runnable means pending and unclaimed, or claimed by a lease that has lapsed - which is how
    /// a run whose process died is recovered without anyone noticing it was gone.
    /// </summary>
    Task<ClaimedRun?> ClaimNextAsync(
        string workerId, TimeSpan lease, int maxAttempts, CancellationToken cancellationToken);

    /// <summary>
    /// Extends the lease and records a heartbeat. Returns false when the claim has been lost,
    /// which a worker must treat as "stop": something else now owns this run.
    /// </summary>
    Task<bool> RenewAsync(
        Guid executionId, string workerId, TimeSpan lease, CancellationToken cancellationToken);

    /// <summary>
    /// Gives up the claim without finishing, so another worker can take it immediately rather than
    /// waiting for the lease to lapse. Used on a clean shutdown.
    /// </summary>
    Task ReleaseAsync(Guid executionId, string workerId, CancellationToken cancellationToken);
}
