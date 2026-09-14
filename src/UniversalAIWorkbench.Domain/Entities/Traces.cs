namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>What kind of step a trace entry describes.</summary>
public enum TraceKind
{
    Capability = 0,
    Model = 1,
    Retrieval = 2
}

/// <summary>
/// One step of one request, recorded with its inputs and outputs so a run can be explained rather
/// than merely summarised.
///
/// This is deliberately NOT the audit trail, and the two must not be merged.
///
/// The audit is permanent, append-only, enforced by a database trigger, and records no payloads -
/// storing arguments there would put customer data into a record that outlives the retention
/// policy of the system it came from. That property is worth keeping exactly as it is.
///
/// A trace is the opposite trade on purpose: it holds the arguments and results, because "why did
/// the agent do that?" cannot be answered without them. So it is off unless switched on, it can be
/// deleted, and every row carries its own expiry. The audit says an action happened; the trace says
/// what it was given and what it returned, for a bounded time.
/// </summary>
public sealed class ExecutionTraceEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string TenantId { get; set; }

    /// <summary>Ties every step of one request together. The same id the user sees.</summary>
    public required string CorrelationId { get; set; }

    /// <summary>The run this belongs to, when it was a workflow rather than a single turn.</summary>
    public Guid? WorkflowExecutionId { get; set; }

    /// <summary>Order within the request, from 1. Assigned by the sink.</summary>
    public int Sequence { get; set; }

    public TraceKind Kind { get; set; }

    /// <summary>Capability name, model id, or the retrieval source.</summary>
    public required string Name { get; set; }

    /// <summary>Arguments as they were passed, truncated to the configured cap.</summary>
    public string? Input { get; set; }

    /// <summary>Result as it was returned, truncated to the configured cap.</summary>
    public string? Output { get; set; }

    /// <summary>succeeded, failed, denied, approval_required, timed_out or error.</summary>
    public required string Status { get; set; }

    public string? ReasonCode { get; set; }

    public long DurationMs { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// When this row may be deleted. Stored on the row rather than computed at sweep time so the
    /// retention of an existing row cannot be silently extended by changing a setting.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; set; }
}
