using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Security;
using UniversalAIWorkbench.Application.Tracing;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Execution traces over PostgreSQL.
///
/// Uses its own context from the factory rather than the request's, for the same reason the audit
/// sink does: a trace of what happened should survive the transaction that was rolled back, since
/// a rolled-back unit of work is precisely the thing somebody will want explained.
///
/// Sequence is taken per correlation id. Two steps written concurrently inside one request can
/// tie, which is accepted: the ordering that matters is the shape of the run, and a tie means the
/// two really did overlap.
/// </summary>
public sealed class ExecutionTraceSink : IExecutionTraceSink
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly IOptionsMonitor<TraceOptions> _options;
    private readonly IPiiDetector _pii;
    private readonly ILogger<ExecutionTraceSink> _logger;

    public ExecutionTraceSink(
        IDbContextFactory<WorkbenchDbContext> factory,
        IOptionsMonitor<TraceOptions> options,
        IPiiDetector pii,
        ILogger<ExecutionTraceSink> logger)
    {
        _factory = factory;
        _options = options;
        _pii = pii;
        _logger = logger;
    }

    public bool Enabled => _options.CurrentValue.Enabled;

    /// <summary>
    /// Masks the things that must not be stored, never failing the trace if it cannot.
    ///
    /// A detector that threw would take down the write it was protecting, and the fallback on
    /// failure has to be "store nothing" rather than "store it unredacted" - the whole point is
    /// that this text has not been examined.
    /// </summary>
    private string? Redact(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            return payload;
        }

        try
        {
            return _pii.Redact(payload);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Redaction failed; the payload was dropped rather than stored.");
            return "[redaction failed - payload not stored]";
        }
    }

    public async Task WriteAsync(TraceStep step, CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;

        if (!options.Enabled)
        {
            return;
        }

        try
        {
            await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var lastSequence = await db.ExecutionTraces
                .IgnoreQueryFilters()
                .Where(entry => entry.CorrelationId == step.CorrelationId
                    && entry.TenantId == step.TenantId)
                .Select(entry => (int?)entry.Sequence)
                .MaxAsync(cancellationToken)
                .ConfigureAwait(false) ?? 0;

            var now = DateTimeOffset.UtcNow;

            db.ExecutionTraces.Add(new ExecutionTraceEntry
            {
                TenantId = step.TenantId,
                CorrelationId = step.CorrelationId,
                WorkflowExecutionId = step.WorkflowExecutionId,
                Sequence = lastSequence + 1,
                Kind = step.Kind,
                Name = step.Name,
                // Redacted before truncation, so a card number split across the cutoff cannot
                // leave half its digits behind.
                //
                // This is the one store in the platform that holds payloads at all - the audit
                // trail deliberately holds none - so it is the one place where "we kept the
                // arguments for debugging" could quietly become "we kept a customer's card
                // number for thirty days". Cards and secrets go; emails and order codes stay,
                // because a trace that hides what was looked up explains nothing and the next
                // person simply turns tracing off.
                Input = Truncate(Redact(step.Input), options.MaxPayloadCharacters),
                Output = Truncate(Redact(step.Output), options.MaxPayloadCharacters),
                Status = step.Status,
                ReasonCode = step.ReasonCode,
                DurationMs = step.DurationMs,
                CreatedAt = now,
                ExpiresAt = now.AddDays(options.RetentionDays)
            });

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Never fails the thing it observes. A capability call that worked and then failed
            // because its trace could not be written would be a diagnostic feature causing the
            // fault it exists to explain.
            _logger.LogWarning(
                ex, "Could not write a trace entry for {Correlation}.", step.CorrelationId);
        }
    }

    public async Task<IReadOnlyList<ExecutionTraceEntry>> ReadAsync(
        string correlationId, string tenantId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;

        return await db.ExecutionTraces
            .AsNoTracking()
            // Filters ignored because the tenant is supplied explicitly below: this also runs from
            // background work, where the ambient tenant may not be assigned.
            .IgnoreQueryFilters()
            // Expired rows are not returned even before the sweep removes them, so the retention
            // promise holds from the moment it lapses rather than from the next sweep.
            .Where(entry => entry.CorrelationId == correlationId
                && entry.TenantId == tenantId
                && entry.ExpiresAt > now)
            .OrderBy(entry => entry.Sequence)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static string? Truncate(string? value, int max)
    {
        if (value is null || value.Length <= max)
        {
            return value;
        }

        // Says so rather than ending mid-token, so a reader can tell a cut payload from a short
        // one - the difference matters when the missing part is what they were looking for.
        return value[..max] + $"… [truncated, {value.Length:N0} characters]";
    }
}
