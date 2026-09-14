namespace UniversalAIWorkbench.Application.Capabilities;

/// <summary>
/// Remembers that a write already happened inside a run, so re-execution does not repeat it.
///
/// Recovery in this platform is re-execution: a run whose process died is reclaimed and started
/// again from the top. That is safe for reads and, until now, safe for high-risk writes only
/// because an approval is consumed after the effect. A LowRiskWrite had nothing.
/// </summary>
public interface ICapabilityIdempotencyStore
{
    /// <summary>
    /// The result of an identical earlier call in this run, or null if there was not one.
    /// </summary>
    Task<string?> FindAsync(
        Guid workflowExecutionId,
        string tenantId,
        string capabilityName,
        string argumentsHash,
        CancellationToken cancellationToken);

    /// <summary>
    /// Records that this call happened.
    ///
    /// Returns false when an identical call was recorded concurrently, which the caller should
    /// treat as "somebody else did this" rather than as an error - two workers briefly overlapping
    /// on one run is exactly the case a unique index is here to settle.
    /// </summary>
    Task<bool> RecordAsync(
        Guid workflowExecutionId,
        string tenantId,
        string capabilityName,
        string argumentsHash,
        string? result,
        CancellationToken cancellationToken);
}
