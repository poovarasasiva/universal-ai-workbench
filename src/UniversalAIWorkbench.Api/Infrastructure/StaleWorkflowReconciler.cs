using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Closes out runs that can no longer be running.
///
/// A run is executed in-process by the background runner. If the process stops - a deploy, a
/// crash, a developer pressing Ctrl+C - anything mid-flight keeps its Pending or Running row
/// forever, because the only thing that would have written the final status went away with it.
/// Nothing else notices. The run list makes this visible: five rows sat at "Running" for two days
/// before anyone could see them, which is precisely why it was worth building the list.
///
/// **A run is only closed out once it has exceeded its own timeout.** That bound is the whole
/// design, and the reason is multi-instance deployment. Failing every Pending or Running row at
/// startup is correct for one instance and destructive for two: instance B would mark instance A's
/// live runs as failed every time it booted, and a rolling deploy would kill work in progress on
/// every release. No legitimate run outlives its configured timeout, whichever instance owns it,
/// so the timeout is a safe thing to judge by without knowing anything about who else is running.
///
/// WaitingForApproval is deliberately excluded. Such a run is not stuck - it is waiting for a
/// person, which can reasonably take days, and the approval carries its own expiry.
/// </summary>
public sealed class StaleWorkflowReconciler : BackgroundService
{
    /// <summary>
    /// Added to the timeout before a run is considered abandoned.
    ///
    /// The engine cancels its own run at the timeout and writes a status, so a row that is still
    /// open a few minutes later had nobody left to write it. The margin stops this racing a run
    /// that is legitimately in its final moments.
    /// </summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Re-checked periodically rather than only at startup: a runner that dies without taking the
    /// process with it leaves the same orphan, and nothing would notice until the next restart.
    /// </summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<WorkflowOptions> _options;
    private readonly ILogger<StaleWorkflowReconciler> _logger;

    public StaleWorkflowReconciler(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<WorkflowOptions> options,
        ILogger<StaleWorkflowReconciler> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Housekeeping must never take the host down. The next pass tries again, and the
                // only cost of a failed pass is that a stale row stays stale a little longer.
                _logger.LogError(ex, "Stale workflow reconciliation failed; will retry.");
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

    private async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();

        // System context: this is maintenance across every tenant, so the global tenant filter has
        // to be stood down deliberately rather than by an absent assignment.
        scope.ServiceProvider.GetRequiredService<TenantProvider>().AssignSystemContext();

        var db = scope.ServiceProvider.GetRequiredService<WorkbenchDbContext>();

        var timeout = TimeSpan.FromSeconds(_options.CurrentValue.TimeoutSeconds) + Grace;
        var cutoff = DateTimeOffset.UtcNow - timeout;

        var stale = await db.WorkflowExecutions
            .Where(run =>
                (run.Status == WorkflowStatus.Pending || run.Status == WorkflowStatus.Running)
                && run.CreatedAt < cutoff)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (stale.Count == 0)
        {
            return;
        }

        foreach (var run in stale)
        {
            run.Status = WorkflowStatus.Failed;

            // Says what happened rather than "failed". Someone reading this row later needs to
            // know the run was abandoned by a restart, not that the workflow itself went wrong -
            // those call for completely different responses.
            run.Error =
                "The run did not finish and its process is no longer active. It was most likely "
                + "interrupted by a restart or a deployment. Nothing was left half-applied: every "
                + "action that had already completed was recorded, and anything that needed "
                + "approval never ran.";

            // Marks the row as closed by reconciliation. CompletedAt below is the moment this was
            // noticed, not the moment the run stopped, so the duration derived from it is not a
            // real elapsed time and must not be presented as one.
            run.Abandoned = true;
            run.StopReason = WorkflowStopReason.Abandoned;

            run.CompletedAt = DateTimeOffset.UtcNow;
            run.UpdatedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogWarning(
            "Closed out {Count} workflow run(s) that outlived the {Timeout}-minute ceiling and had "
            + "no active process.",
            stale.Count, timeout.TotalMinutes);
    }
}
