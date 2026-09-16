using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Notifications;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Closes work that is waiting for a person who is not coming.
///
/// Two kinds: an approval nobody decided, and a question nobody answered. They are swept together
/// because the reasoning is identical and the alternative is two background services differing
/// only in which table they read.
///
/// Before this, an expired approval did nothing at all: the row sat Pending past its expiry and the
/// run sat WaitingForApproval indefinitely. Nothing was unsafe - the action had not happened, and
/// the gate refuses an expired approval - but "waiting for a person" and "waiting for a person who
/// is never coming" looked identical in the queue and in the run list.
///
/// The action taken is the one the policy rule chose, and **none of them approve**. A timeout is the
/// absence of a decision; a system that read silence as consent would turn an unattended queue into
/// a rubber stamp, which is the precise failure an approval gate exists to prevent.
/// </summary>
public sealed class ApprovalTimeoutService : BackgroundService
{
    /// <summary>
    /// The longest gap between sweeps. Approvals expire on a scale of hours, so a few minutes of
    /// lag between expiry and the run closing costs nothing and keeps the query rare.
    /// </summary>
    private static readonly TimeSpan MaxInterval = TimeSpan.FromMinutes(5);

    /// <summary>The shortest, so a misconfigured expiry cannot turn this into a busy loop.</summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How much longer an escalated approval gets. One window, once.
    /// </summary>
    private static readonly TimeSpan EscalationWindow = TimeSpan.FromHours(24);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<ApprovalOptions> _options;
    private readonly ILogger<ApprovalTimeoutService> _logger;

    public ApprovalTimeoutService(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<ApprovalOptions> options,
        ILogger<ApprovalTimeoutService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Sweeps often enough to mean something, derived rather than configured separately.
    ///
    /// A sweep slower than the expiry window would make the deadline advisory: a request set to
    /// expire in a minute would sit decidable for five. Deriving it also keeps the short windows
    /// that make this path testable from needing a second setting nobody would remember to change.
    /// </summary>
    private TimeSpan Interval
    {
        get
        {
            var options = _options.CurrentValue;

            // The shorter of the two windows, because this sweep now closes both approvals and
            // questions. Pacing it by the approval expiry alone would let a deployment set a short
            // question deadline and have it enforced late - a deadline that is advisory in exactly
            // the way this interval exists to prevent.
            var shortest = Math.Min(
                Math.Max(1, options.ExpiryMinutes),
                Math.Max(1, options.QuestionExpiryMinutes));

            var quarter = TimeSpan.FromMinutes(shortest / 4.0);

            return quarter > MaxInterval ? MaxInterval : quarter < MinInterval ? MinInterval : quarter;
        }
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
                // Never let one bad pass end the service. The next sweep sees the same rows.
                _logger.LogError(ex, "The approval timeout sweep failed. It will run again.");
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

        var factory = scope.ServiceProvider
            .GetRequiredService<IDbContextFactory<WorkbenchDbContext>>();

        var audit = scope.ServiceProvider.GetRequiredService<IAuditSink>();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationSender>();

        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;

        // IgnoreQueryFilters because this sweeps every tenant: it runs on no tenant's request and
        // has no ambient tenant to filter by. Each row carries its own TenantId into the audit
        // entry it writes, so nothing crosses between them.
        var expired = await db.Approvals
            .IgnoreQueryFilters()
            .Where(approval => approval.Status == ApprovalStatus.Pending && approval.ExpiresAt <= now)
            .OrderBy(approval => approval.ExpiresAt)
            .Take(100)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var approval in expired)
        {
            await ActOnAsync(db, audit, notifications, approval, now, cancellationToken)
                .ConfigureAwait(false);
        }

        await SweepQuestionsAsync(db, audit, notifications, now, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Closes runs that asked a question nobody answered.
    ///
    /// Nothing else would. A suspended run is past the engine's own timeout - that applies while it
    /// executes, and it has already returned - so without this a question sits in the run list for
    /// ever, indistinguishable from one somebody is about to answer.
    ///
    /// It matters most where nobody could answer even in principle. A scheduled run executes as a
    /// service identity no person can sign in as, and only the requester may answer a question, so a
    /// schedule whose agent asks something produces a run that is unanswerable by construction.
    /// </summary>
    private async Task SweepQuestionsAsync(
        WorkbenchDbContext db,
        IAuditSink audit,
        INotificationSender notifications,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var deadline = now.AddMinutes(-Math.Max(1, _options.CurrentValue.QuestionExpiryMinutes));

        var unanswered = await db.WorkflowExecutions
            .IgnoreQueryFilters()
            .Where(run => run.Status == WorkflowStatus.WaitingForInput
                && run.QuestionAskedAt != null
                && run.QuestionAskedAt <= deadline)
            .OrderBy(run => run.QuestionAskedAt)
            .Take(100)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var run in unanswered)
        {
            // Cancelled rather than failed: nothing went wrong, and nothing was changed. The run
            // asked a reasonable question and nobody was there.
            run.Status = WorkflowStatus.Cancelled;
            run.StopReason = WorkflowStopReason.Timeout;
            run.CompletedAt = now;
            run.Error =
                "The run asked a question and nobody answered before the deadline. "
                + "Nothing was changed.";

            run.ClaimedBy = null;
            run.LeaseExpiresAt = null;

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            await audit.WriteAsync(new AuditEntry
            {
                CorrelationId = run.CorrelationId,
                TenantId = run.TenantId,

                // System, not the requester. Nobody did this, which is what the record should say.
                UserId = "system",
                Action = "workflow.question_unanswered",
                Resource = run.Id.ToString(),
                Risk = RiskLevel.Read,
                Result = "cancelled",
                TimestampUtc = now
            }, cancellationToken).ConfigureAwait(false);

            // To the requester, who is the only person who could have answered. A service identity
            // has no inbox, and the notification then exists only as a log line - which is still
            // the record that the schedule asked something nobody could answer.
            await notifications.SendAsync(
                new Notification(
                    run.TenantId,
                    run.RequestedBy,
                    NotificationKind.QuestionAsked,
                    "A run was closed because its question went unanswered",
                    "Nothing was changed. Start it again with the missing detail included.",
                    $"/workflows/{run.Id}"),
                cancellationToken).ConfigureAwait(false);

            _logger.LogWarning(
                "Run {RunId} asked {Requester} a question that went unanswered; it was closed.",
                run.Id, run.RequestedBy);
        }
    }

    private async Task ActOnAsync(
        WorkbenchDbContext db,
        IAuditSink audit,
        INotificationSender notifications,
        Approval approval,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var outcome = ApprovalTimeoutPolicy.Decide(
            approval.TimeoutAction, alreadyEscalated: approval.EscalatedAt is not null);

        if (outcome == ApprovalTimeoutOutcome.Escalate)
        {
            approval.EscalatedAt = now;
            approval.ExpiresAt = now + EscalationWindow;

            // Escalating RAISES the bar - it never drops the role requirement. Widening the set of
            // people who may approve after a wait would make waiting a way around the restriction:
            // ignore a request for a day and it becomes approvable by anyone.
            approval.ApproverRole = Roles.Admin;

            await SaveAndAuditAsync(
                db, audit, approval, "approval.escalated", "escalated",
                $"Nobody decided in time. Escalated to {Roles.Admin} for a further "
                + $"{EscalationWindow.TotalHours:N0} hours.",
                cancellationToken).ConfigureAwait(false);

            _logger.LogWarning(
                "Approval {ApprovalId} for {Capability} was escalated after nobody decided.",
                approval.Id, approval.CapabilityName);

            await notifications.SendAsync(
                new Notification(
                    approval.TenantId,
                    Roles.Admin,
                    NotificationKind.ApprovalEscalated,
                    $"Escalated: {approval.CapabilityName} was not decided in time",
                    "It now needs an administrator, and has one more window before it is refused.",
                    "/approvals"),
                cancellationToken).ConfigureAwait(false);

            return;
        }

        approval.Status = ApprovalStatus.Expired;
        approval.DecidedAt = now;

        var execution = await db.WorkflowExecutions
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(run => run.Id == approval.WorkflowExecutionId, cancellationToken)
            .ConfigureAwait(false);

        if (execution is not null && execution.Status == WorkflowStatus.WaitingForApproval)
        {
            // Reject and Cancel both end the run, and the difference is recorded rather than
            // cosmetic: Approver says the action was refused for want of a decision, Timeout says
            // the run was abandoned. They read differently in the run list and in the audit trail,
            // which is where somebody asks what happened.
            var cancelled = outcome == ApprovalTimeoutOutcome.Cancel;

            execution.Status = WorkflowStatus.Cancelled;
            execution.StopReason = cancelled ? WorkflowStopReason.Timeout : WorkflowStopReason.Approver;
            execution.CompletedAt = now;
            execution.Error = cancelled
                ? "The run was abandoned: nobody decided on the action it was waiting for. Nothing was changed."
                : "The action was refused because nobody approved it in time. Nothing was changed.";

            // Released, in case a worker still holds the claim from when it parked the run.
            execution.ClaimedBy = null;
            execution.LeaseExpiresAt = null;
        }

        await SaveAndAuditAsync(
            db, audit, approval, "approval.expired",
            outcome == ApprovalTimeoutOutcome.Cancel ? "cancelled" : "rejected",
            "Nobody decided before the deadline. Nothing was changed.",
            cancellationToken).ConfigureAwait(false);

        _logger.LogWarning(
            "Approval {ApprovalId} for {Capability} expired with no decision; the run was closed ({Action}).",
            approval.Id, approval.CapabilityName, approval.TimeoutAction);

        // To the person who asked for it, not to the approvers. They are the one whose work
        // stopped, and telling the approvers that something they did not decide has now been
        // refused is a notification about their own inaction that they can do nothing with.
        await notifications.SendAsync(
            new Notification(
                approval.TenantId,
                approval.RequestedBy,
                NotificationKind.ApprovalExpired,
                $"Not approved in time: {approval.CapabilityName}",
                "Nobody decided before the deadline, so the run was closed. Nothing was changed.",
                $"/workflows/{approval.WorkflowExecutionId}"),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task SaveAndAuditAsync(
        WorkbenchDbContext db,
        IAuditSink audit,
        Approval approval,
        string action,
        string result,
        string reason,
        CancellationToken cancellationToken)
    {
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Audited under the approval's own tenant, with no user: nobody did this, which is exactly
        // what the record should say. Attributing it to a person would be a small lie in the one
        // place the system is meant to be literal.
        await audit.WriteAsync(new AuditEntry
        {
            CorrelationId = approval.Id.ToString(),
            TenantId = approval.TenantId,
            UserId = "system",
            Action = action,
            Resource = approval.WorkflowExecutionId.ToString(),
            Tool = approval.CapabilityName,
            Risk = approval.Risk,
            Result = result,
            ReasonCode = reason,
            TimestampUtc = DateTimeOffset.UtcNow
        }, cancellationToken).ConfigureAwait(false);
    }
}
