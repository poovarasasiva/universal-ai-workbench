using Cronos;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Quotas;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Starts scheduled work by putting it on the ordinary queue.
///
/// It does one thing when a schedule is due: write the same row a person clicking "run" would
/// write. Nothing about the run that follows is special - same tenancy, same authorization, same
/// budgets, same audit trail, same resumption after a restart. A scheduler that invoked agents
/// directly would be a second entrance to the platform with none of those, and it would be the
/// entrance used unattended at three in the morning.
///
/// This also closes the unmetered-background-calls gap: every run it creates carries a tenant, so
/// its model calls are counted against that tenant's allowance like everybody else's.
/// </summary>
public sealed class ScheduleService : BackgroundService
{
    /// <summary>
    /// How often to look for due schedules.
    ///
    /// A minute, because cron's finest granularity is a minute and checking more often would only
    /// find the same rows again. It also bounds how late a job can be, which is the number somebody
    /// actually cares about.
    /// </summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ScheduleService> _logger;

    public ScheduleService(IServiceScopeFactory scopeFactory, ILogger<ScheduleService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // One bad pass must not end the service - the next sweep sees the same rows, and a
                // scheduler that stops silently is worse than one that misses a beat.
                _logger.LogError(ex, "The schedule sweep failed. It will run again.");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();

        var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<WorkbenchDbContext>>();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditSink>();
        var runner = scope.ServiceProvider.GetRequiredService<IBackgroundWorkflowRunner>();

        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;

        // IgnoreQueryFilters: this runs on no tenant's request and has no ambient tenant. Each row
        // carries its own, which is what the run it creates is stamped with.
        var due = await db.Schedules
            .IgnoreQueryFilters()
            .Where(schedule => schedule.Enabled
                && schedule.NextDueAt != null
                && schedule.NextDueAt <= now)
            .OrderBy(schedule => schedule.NextDueAt)
            .Take(50)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var schedule in due)
        {
            await FireAsync(db, audit, schedule, now, cancellationToken).ConfigureAwait(false);
        }

        if (due.Count > 0)
        {
            runner.Notify();
        }
    }

    private async Task FireAsync(
        WorkbenchDbContext db,
        IAuditSink audit,
        Schedule schedule,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Advanced before the run is created, and saved in the same transaction below.
        //
        // The order matters: if the run were queued first and this failed, the schedule would still
        // be due and would queue the same work again on the next sweep, indefinitely. A missed
        // occurrence is recoverable; a loop that fills the queue is not.
        schedule.NextDueAt = NextOccurrence(schedule, now);
        schedule.LastFiredAt = now;

        var run = new WorkflowExecution
        {
            TenantId = schedule.TenantId,
            WorkflowName = schedule.Kind == ScheduleKind.Agent ? "agent" : schedule.Target,
            Input = schedule.Kind == ScheduleKind.Agent
                ? System.Text.Json.JsonSerializer.Serialize(
                    new { agent = schedule.Target, goal = schedule.Input })
                : schedule.Input,

            // The service identity, not whoever created the schedule. Their account may be closed
            // and their roles revoked; a job still running under it would be exercising permissions
            // nobody has reviewed since.
            RequestedBy = schedule.RunAsUser,
            RequestedByRoles = schedule.RunAsRoles,
            CorrelationId = $"schedule-{schedule.Id:N}-{now:yyyyMMddHHmm}",
            Status = WorkflowStatus.Pending
        };

        db.WorkflowExecutions.Add(run);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await audit.WriteAsync(new AuditEntry
        {
            CorrelationId = run.CorrelationId,
            TenantId = schedule.TenantId,
            UserId = schedule.RunAsUser,
            Action = "schedule.fired",
            Resource = run.Id.ToString(),
            Tool = schedule.Target,
            Risk = RiskLevel.Read,
            Result = "queued",
            ReasonCode = schedule.Name,
            TimestampUtc = now
        }, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Schedule {Schedule} for {TenantId} queued run {RunId}; next due {NextDue}.",
            schedule.Name, schedule.TenantId, run.Id, schedule.NextDueAt);
    }

    /// <summary>
    /// The next time a schedule is due, or null when its expression will never fire again.
    /// </summary>
    /// <remarks>
    /// A malformed expression disables the schedule rather than throwing. The sweep handles every
    /// due schedule in one pass, and one unparseable row must not stop the others - which is what
    /// an exception here would do, every minute, for as long as the row existed.
    /// </remarks>
    public static DateTimeOffset? NextOccurrence(Schedule schedule, DateTimeOffset after)
    {
        try
        {
            // Six-field expressions are allowed so a schedule can be second-precise, which matters
            // only for tests - but a test that has to wait a minute is a test nobody runs.
            var expression = CronExpression.Parse(
                schedule.Cron,
                schedule.Cron.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 5
                    ? CronFormat.IncludeSeconds
                    : CronFormat.Standard);

            return expression.GetNextOccurrence(after, TimeZoneInfo.Utc);
        }
        catch (CronFormatException)
        {
            return null;
        }
    }
}
