using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Audit;

/// <summary>
/// One append-only record of a security-relevant action.
///
/// Deliberately records metadata, not payloads: who, what, which tenant, what risk, what outcome.
/// Storing the arguments would put customer data into the audit trail, where it would outlive the
/// retention policy of the system it came from.
/// </summary>
public sealed record AuditEntry
{
    public Guid AuditId { get; init; } = Guid.CreateVersion7();
    public required string CorrelationId { get; init; }
    public required string TenantId { get; init; }
    public required string UserId { get; init; }
    public required string Action { get; init; }
    public string? Resource { get; init; }
    public string? Tool { get; init; }
    public required RiskLevel Risk { get; init; }

    /// <summary>One of: succeeded, failed, denied, approval_required, timed_out, error.</summary>
    public required string Result { get; init; }

    /// <summary>Stable failure code when the action did not succeed.</summary>
    public string? ReasonCode { get; init; }

    public required DateTimeOffset TimestampUtc { get; init; }
}

/// <summary>
/// Append-only from the perspective of application code: there is no update or delete.
/// </summary>
public interface IAuditSink
{
    Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken);
}
