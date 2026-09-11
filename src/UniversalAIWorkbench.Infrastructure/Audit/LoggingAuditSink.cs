using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Audit;

namespace UniversalAIWorkbench.Infrastructure.Audit;

/// <summary>
/// Writes audit entries to the structured log pipeline.
///
/// This is the fallback sink used until the database-backed sink lands in Phase 3. It is a real
/// implementation rather than a no-op on purpose: an audit trail that silently discards entries is
/// worse than no audit trail, because it looks like one.
/// </summary>
public sealed class LoggingAuditSink : IAuditSink
{
    private readonly ILogger<LoggingAuditSink> _logger;

    public LoggingAuditSink(ILogger<LoggingAuditSink> logger) => _logger = logger;

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        // Logged at Information so audit records survive default production log levels.
        _logger.LogInformation(
            "Audit {AuditId}: {UserId}@{TenantId} {Action} risk={Risk} result={Result} reason={ReasonCode} correlation={CorrelationId}",
            entry.AuditId,
            entry.UserId,
            entry.TenantId,
            entry.Action,
            entry.Risk,
            entry.Result,
            entry.ReasonCode ?? "-",
            entry.CorrelationId);

        return Task.CompletedTask;
    }
}
