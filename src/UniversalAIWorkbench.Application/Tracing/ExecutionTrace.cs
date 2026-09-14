using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Application.Tracing;

/// <summary>One step to record. The sink assigns sequence and expiry.</summary>
public sealed record TraceStep
{
    public required string CorrelationId { get; init; }
    public required string TenantId { get; init; }
    public Guid? WorkflowExecutionId { get; init; }
    public required TraceKind Kind { get; init; }
    public required string Name { get; init; }
    public string? Input { get; init; }
    public string? Output { get; init; }
    public required string Status { get; init; }
    public string? ReasonCode { get; init; }
    public long DurationMs { get; init; }
}

/// <summary>
/// Records what a step was given and what it returned.
///
/// Writing must never fail the thing it is observing. A trace is a debugging aid; a capability
/// call that succeeded and then failed because its trace could not be written would be a diagnostic
/// feature causing the fault it exists to explain. Implementations swallow and log.
/// </summary>
public interface IExecutionTraceSink
{
    /// <summary>True when tracing is on. Checked by callers to avoid serialising payloads for nothing.</summary>
    bool Enabled { get; }

    Task WriteAsync(TraceStep step, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExecutionTraceEntry>> ReadAsync(
        string correlationId, string tenantId, CancellationToken cancellationToken);
}

/// <summary>
/// The sink used when tracing is off, which is the default.
///
/// A null object rather than a null reference: every call site would otherwise need a check, and
/// the one that forgot would be the one that threw in production.
/// </summary>
public sealed class DisabledTraceSink : IExecutionTraceSink
{
    public bool Enabled => false;

    public Task WriteAsync(TraceStep step, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<IReadOnlyList<ExecutionTraceEntry>> ReadAsync(
        string correlationId, string tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ExecutionTraceEntry>>([]);
}
