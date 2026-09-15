using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Application.Evaluation;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>Stored evaluation runs, in PostgreSQL.</summary>
public sealed class EvaluationStore : IEvaluationStore
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;

    public EvaluationStore(IDbContextFactory<WorkbenchDbContext> factory) => _factory = factory;

    public async Task<Guid> StartAsync(
        CallerContext caller,
        string dataset,
        EvaluationConditions conditions,
        CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var run = new EvaluationRun
        {
            TenantId = caller.TenantId,
            Dataset = dataset,
            Subject = conditions.Subject,
            SubjectVersion = conditions.SubjectVersion,
            PromptHash = conditions.PromptHash,

            // Conditions are captured at the start, not the end. A run that takes ten minutes could
            // otherwise record a configuration edited halfway through it.
            Models = conditions.Models is null
                ? null
                : JsonSerializer.Serialize(conditions.Models, RunStateJson.Options),

            EmbeddingVersion = conditions.EmbeddingVersion,
            StartedBy = caller.UserId
        };

        db.EvaluationRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return run.Id;
    }

    public async Task RecordAsync(
        Guid runId, EvaluationResult result, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        result.EvaluationRunId = runId;
        db.EvaluationResults.Add(result);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task CompleteAsync(Guid runId, long durationMs, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var run = await db.EvaluationRuns
            .FirstOrDefaultAsync(record => record.Id == runId, cancellationToken)
            .ConfigureAwait(false);

        if (run is null)
        {
            return;
        }

        var results = await db.EvaluationResults
            .Where(record => record.EvaluationRunId == runId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        run.CaseCount = results.Count;

        // Both numbers, because they answer different questions. A suite can improve its average
        // while breaking a case that used to pass completely, and only the second number shows it.
        run.CasesFullyPassed = results.Count(result => result.ChecksTotal > 0
            && result.ChecksPassed == result.ChecksTotal);

        run.Score = results.Count == 0 ? 0 : results.Average(result => result.Fraction);
        run.DurationMs = durationMs;
        run.CompletedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<EvaluationSummary>> ListAsync(
        string? dataset, int limit, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var query = db.EvaluationRuns.AsQueryable();

        if (!string.IsNullOrWhiteSpace(dataset))
        {
            query = query.Where(run => run.Dataset == dataset);
        }

        var runs = await query
            .OrderByDescending(run => run.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return runs.Select(Project).ToList();
    }

    public async Task<EvaluationSummary?> GetAsync(Guid runId, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var run = await db.EvaluationRuns
            .FirstOrDefaultAsync(record => record.Id == runId, cancellationToken)
            .ConfigureAwait(false);

        return run is null ? null : Project(run);
    }

    public async Task<IReadOnlyList<EvaluationResult>> ResultsAsync(
        Guid runId, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Joined through the run so the tenant filter applies. Results have no tenant of their own -
        // they belong to a run, and a result reachable without its run would be reachable without
        // its tenant.
        return await db.EvaluationResults
            .Where(result => db.EvaluationRuns.Any(run => run.Id == result.EvaluationRunId)
                && result.EvaluationRunId == runId)
            .OrderBy(result => result.CaseId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static EvaluationSummary Project(EvaluationRun run) => new(
        run.Id,
        run.Dataset,
        run.Subject,
        run.SubjectVersion,
        run.PromptHash,
        run.CaseCount,
        run.CasesFullyPassed,
        run.Score,
        run.CreatedAt,
        run.CompletedAt);
}
