using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// The run journal over PostgreSQL.
///
/// Two things here are deliberate and easy to get wrong.
///
/// **The sequence is assigned inside a transaction**, from the highest already stored. Two workflow
/// steps can run at once, so a number chosen by the caller is a number two callers can choose
/// simultaneously - which is precisely how parallel steps once ended up both numbered 2, with one
/// of them left Running for ever. The unique index is the backstop; the transaction is what stops
/// it being hit.
///
/// **A failed append never fails the run.** The journal is evidence about the work, not part of it.
/// </summary>
public sealed class RunJournalStore : IRunJournal
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly ILogger<RunJournalStore> _logger;

    // No ITenantProvider. The tenant is read from the run itself, because a background worker
    // resuming a run has no ambient tenant - and a journal written under a null one would produce
    // entries the owning tenant could never read back through the global filter.
    public RunJournalStore(
        IDbContextFactory<WorkbenchDbContext> factory, ILogger<RunJournalStore> logger)
    {
        _factory = factory;
        _logger = logger;
    }

    public async Task AppendAsync(
        Guid executionId,
        RunEventType type,
        CancellationToken cancellationToken,
        string? name = null,
        object? metadata = null,
        string? traceCorrelationId = null)
    {
        try
        {
            await using var db = await _factory
                .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            // The tenant of the run, not of the ambient scope. A background worker resuming a run
            // has no request tenant, and writing the journal under a null tenant would produce
            // entries the owning tenant could never read back through the global filter.
            var tenantId = await db.WorkflowExecutions
                .IgnoreQueryFilters()
                .Where(execution => execution.Id == executionId)
                .Select(execution => execution.TenantId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            if (tenantId is null)
            {
                return;
            }

            // Through the execution strategy, not around it. The connection is configured with
            // EnableRetryOnFailure, and that strategy refuses a user-initiated transaction outright
            // - it cannot replay half of one. Every journal write threw here and was swallowed by
            // the catch below, so the journal was silently empty while the runs looked healthy.
            //
            // The retry is also what makes the unique index safe under concurrency: two steps
            // finishing together can read the same maximum sequence, and the loser of that race
            // gets a unique violation and runs the whole block again with a fresh number.
            var strategy = db.Database.CreateExecutionStrategy();

            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await db.Database
                    .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

                var next = 1 + await db.RunEvents
                    .IgnoreQueryFilters()
                    .Where(record => record.WorkflowExecutionId == executionId)
                    .Select(record => (int?)record.Sequence)
                    .MaxAsync(cancellationToken)
                    .ConfigureAwait(false) ?? 1;

                db.RunEvents.Add(new RunEvent
                {
                    TenantId = tenantId,
                    WorkflowExecutionId = executionId,
                    Sequence = next,
                    Type = type,
                    Name = Truncate(name, 256),
                    Metadata = metadata is null
                        ? null
                        : JsonSerializer.Serialize(metadata, RunStateJson.Options),
                    TraceCorrelationId = traceCorrelationId
                });

                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Deliberately swallowed. A run that produced a good answer must not be failed because
            // its history could not be written.
            _logger.LogWarning(
                ex, "Could not append a {Type} event for run {ExecutionId}.", type, executionId);
        }
    }

    public async Task<IReadOnlyList<RunJournalEntry>> ReadAsync(
        Guid executionId, int afterSequence, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Tenant filter left on. This is a read path reachable from an HTTP request, and the whole
        // point of the filter is that a run id from another tenant returns nothing.
        var records = await db.RunEvents
            .Where(record => record.WorkflowExecutionId == executionId
                && record.Sequence > afterSequence)
            .OrderBy(record => record.Sequence)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return records.Select(record => new RunJournalEntry(
            record.Sequence,
            record.Type,
            record.Name,
            Deserialise(record.Metadata),
            record.TraceCorrelationId,
            record.At)).ToList();
    }

    private static IReadOnlyDictionary<string, object?>? Deserialise(string? metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, object?>>(
                metadata, RunStateJson.Options);
        }
        catch (JsonException)
        {
            // Stored JSON that will not parse is a bug, but not one worth failing a read for: the
            // event still says what happened and when, which is most of its value.
            return null;
        }
    }

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}

/// <summary>
/// Run checkpoints over PostgreSQL. One row per run, replaced in place.
/// </summary>
public sealed class RunCheckpointStore : IRunCheckpointStore
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly ILogger<RunCheckpointStore> _logger;

    public RunCheckpointStore(
        IDbContextFactory<WorkbenchDbContext> factory, ILogger<RunCheckpointStore> logger)
    {
        _factory = factory;
        _logger = logger;
    }

    public async Task SaveAsync<TState>(
        Guid executionId, TState state, int completedSteps, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var tenantId = await db.WorkflowExecutions
            .IgnoreQueryFilters()
            .Where(execution => execution.Id == executionId)
            .Select(execution => execution.TenantId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (tenantId is null)
        {
            return;
        }

        var existing = await db.RunCheckpoints
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                record => record.WorkflowExecutionId == executionId, cancellationToken)
            .ConfigureAwait(false);

        var json = JsonSerializer.Serialize(state, RunStateJson.Options);

        if (existing is null)
        {
            db.RunCheckpoints.Add(new RunCheckpoint
            {
                TenantId = tenantId,
                WorkflowExecutionId = executionId,
                State = json,
                CompletedSteps = completedSteps
            });
        }
        else
        {
            existing.State = json;
            existing.CompletedSteps = completedSteps;
            existing.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<TState?> LoadAsync<TState>(
        Guid executionId, CancellationToken cancellationToken)
        where TState : class
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Filters ignored: the reader is the background runner resuming a run, which has no
        // ambient tenant. It is reached only with an execution id the queue already handed out.
        var record = await db.RunCheckpoints
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(
                checkpoint => checkpoint.WorkflowExecutionId == executionId, cancellationToken)
            .ConfigureAwait(false);

        if (record is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TState>(record.State, RunStateJson.Options);
        }
        catch (JsonException ex)
        {
            // A checkpoint that will not deserialise - most likely written by an older version -
            // is treated as no checkpoint. Starting the work again is wasteful but correct;
            // guessing at half-read state is neither.
            _logger.LogWarning(
                ex, "Checkpoint for run {ExecutionId} could not be read; starting from the beginning.",
                executionId);

            return null;
        }
    }

    public async Task ClearAsync(Guid executionId, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        await db.RunCheckpoints
            .IgnoreQueryFilters()
            .Where(record => record.WorkflowExecutionId == executionId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
