using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Security;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Notifications;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Infrastructure.Approvals;

/// <summary>
/// Durable approvals.
///
/// Uses its own short-lived contexts from the factory because an approval outlives the request that
/// created it - often by hours - and the decision arrives on an entirely different request, very
/// possibly in a different process.
/// </summary>
public sealed class ApprovalStore : IApprovalGate, IApprovalService
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly IAuditSink _audit;
    private readonly IOptionsMonitor<ApprovalOptions> _options;
    private readonly IPiiDetector _pii;
    private readonly INotificationSender _notifications;
    private readonly ILogger<ApprovalStore> _logger;

    public ApprovalStore(
        IDbContextFactory<WorkbenchDbContext> factory,
        IAuditSink audit,
        IOptionsMonitor<ApprovalOptions> options,
        IPiiDetector pii,
        INotificationSender notifications,
        ILogger<ApprovalStore> logger)
    {
        _factory = factory;
        _audit = audit;
        _options = options;
        _pii = pii;
        _notifications = notifications;
        _logger = logger;
    }

    /// <summary>
    /// Finds an approval that authorises this exact action.
    ///
    /// Every condition here is load-bearing, and all of them are expressed in the query rather than
    /// checked afterwards, so there is no path that reads a row and then forgets to validate it:
    /// the right run, the right capability, the right arguments by hash, an Approved status, and
    /// not past its expiry.
    /// </summary>
    public async Task<ApprovalGrant?> FindGrantAsync(
        Guid workflowExecutionId,
        string capabilityName,
        string argumentsHash,
        CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;

        var approval = await db.Approvals
            .AsNoTracking()
            .Where(record =>
                record.WorkflowExecutionId == workflowExecutionId
                && record.CapabilityName == capabilityName
                && record.ArgumentsHash == argumentsHash
                && record.Status == ApprovalStatus.Approved
                && record.ExpiresAt > now)
            .OrderByDescending(record => record.DecidedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return approval is null
            ? null
            : new ApprovalGrant(approval.Id, approval.DecidedBy ?? "unknown", approval.DecidedAt ?? now);
    }

    public async Task<Guid> RequestAsync(
        Guid workflowExecutionId,
        CallerContext caller,
        string capabilityName,
        RiskLevel risk,
        string arguments,
        string argumentsHash,
        string rationale,
        string expectedEffect,
        int approvalsRequired,
        string? approverRole,
        PolicyTimeoutAction timeoutAction,
        CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // An identical pending request for the same run and arguments is reused rather than
        // duplicated. A retried or resumed workflow would otherwise pile up approval requests for
        // one action, and a human would have to decide the same thing repeatedly.
        var existing = await db.Approvals
            .FirstOrDefaultAsync(
                record => record.WorkflowExecutionId == workflowExecutionId
                    && record.CapabilityName == capabilityName
                    && record.ArgumentsHash == argumentsHash
                    && record.Status == ApprovalStatus.Pending,
                cancellationToken)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            return existing.Id;
        }

        var approval = new Approval
        {
            WorkflowExecutionId = workflowExecutionId,
            TenantId = caller.TenantId,
            CapabilityName = capabilityName,
            Risk = risk,
            Arguments = arguments,
            ArgumentsHash = argumentsHash,
            Rationale = rationale,
            ExpectedEffect = expectedEffect,
            ApprovalsRequired = Math.Max(1, approvalsRequired),
            ApproverRole = approverRole,
            TimeoutAction = timeoutAction,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, _options.CurrentValue.ExpiryMinutes)),
            RequestedBy = caller.UserId,
            Status = ApprovalStatus.Pending
        };

        db.Approvals.Add(approval);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Approval {ApprovalId} requested for {Capability} ({Risk}) on run {ExecutionId}.",
            approval.Id, capabilityName, risk, workflowExecutionId);

        // A queue nobody is told about is not a control. Addressed to the role that can decide
        // rather than to a person, because the platform keeps no address book and the point is
        // that whoever is on duty sees it.
        //
        // No arguments in the message. The recipient follows the link and sees them behind the
        // platform's own authorization - see INotificationSender.
        await _notifications.SendAsync(
            new Notification(
                caller.TenantId,
                approverRole ?? Roles.Admin,
                NotificationKind.ApprovalRequested,
                $"Approval needed: {capabilityName}",
                approvalsRequired > 1
                    ? $"{approvalsRequired} separate approvals are needed before this runs. Nothing has happened yet."
                    : "Nothing has happened yet. It runs only once somebody approves it.",
                $"/approvals"),
            cancellationToken).ConfigureAwait(false);

        return approval.Id;
    }

    public async Task ConsumeAsync(Guid approvalId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var approval = await db.Approvals
            .FirstOrDefaultAsync(record => record.Id == approvalId, cancellationToken)
            .ConfigureAwait(false);

        if (approval is null)
        {
            return;
        }

        // Expiring it on use is how single-use is enforced: FindGrantAsync requires Approved, so a
        // consumed approval can never authorise a second execution of the same action.
        approval.ExpiresAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PendingApproval>> GetPendingAsync(
        string tenantId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;

        return await db.Approvals
            .AsNoTracking()
            .Where(record => record.TenantId == tenantId
                && record.Status == ApprovalStatus.Pending
                && record.ExpiresAt > now)
            .OrderBy(record => record.RequestedAt)
            .Select(record => new PendingApproval(
                record.Id,
                record.WorkflowExecutionId,
                record.CapabilityName,
                record.Risk.ToString(),
                // The edited arguments when there are any: an approver must be looking at what
                // will actually run, not at the version a colleague already rejected.
                record.EditedArguments ?? record.Arguments,
                record.Rationale,
                record.ExpectedEffect,
                db.WorkflowExecutions
                    .Where(execution => execution.Id == record.WorkflowExecutionId)
                    .Select(execution => execution.RequestedBy)
                    .FirstOrDefault() ?? "unknown",
                record.RequestedAt,
                record.ExpiresAt,
                record.ApprovalsRequired,
                db.ApprovalVotes.Count(vote => vote.ApprovalId == record.Id && vote.Approved),
                record.ApproverRole,
                record.EditedBy))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The arguments a person substituted for the model's, for this run and capability.
    ///
    /// Looks only at approvals that are Pending or Approved. An edit attached to a rejected or
    /// expired request must not resurface later and quietly steer a fresh call - the decision that
    /// killed it applied to those arguments too.
    /// </summary>
    public async Task<string?> FindEditedArgumentsAsync(
        Guid workflowExecutionId, string capabilityName, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await db.Approvals
            .AsNoTracking()
            .Where(record =>
                record.WorkflowExecutionId == workflowExecutionId
                && record.CapabilityName == capabilityName
                && record.EditedArguments != null
                && (record.Status == ApprovalStatus.Pending || record.Status == ApprovalStatus.Approved))
            .OrderByDescending(record => record.EditedAt)
            .Select(record => record.EditedArguments)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Replaces a pending approval's arguments and terms, and discards every vote cast so far.
    /// </summary>
    public async Task<Result> ReviseAsync(
        Guid approvalId,
        string arguments,
        string argumentsHash,
        int approvalsRequired,
        string? approverRole,
        CallerContext editor,
        CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var approval = await db.Approvals
            .FirstOrDefaultAsync(
                record => record.Id == approvalId && record.TenantId == editor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        if (approval is null)
        {
            return Error.NotFound("approval.not_found", "No such approval.");
        }

        if (approval.Status != ApprovalStatus.Pending)
        {
            return Error.Conflict(
                "approval.already_decided",
                $"This approval was already {approval.Status.ToString().ToLowerInvariant()}.");
        }

        var votes = await db.ApprovalVotes
            .Where(vote => vote.ApprovalId == approvalId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Every vote goes. An approval is consent to specific arguments, and these are no longer
        // those arguments - keeping the votes would let one approver change the amount after
        // another had agreed to it, turning consent for one action into authority for a different
        // one. That is precisely the substitution the argument hash exists to prevent, and it would
        // be worse coming from inside the approval screen than from a model.
        db.ApprovalVotes.RemoveRange(votes);

        approval.EditedArguments = arguments;
        approval.EditedBy = editor.UserId;
        approval.EditedAt = DateTimeOffset.UtcNow;

        // The hash follows the arguments, so the grant the capability layer looks for is the one
        // for what will actually run.
        approval.ArgumentsHash = argumentsHash;

        // Recomputed by the caller against the edited arguments, because an edit can cross a
        // threshold: raising an amount past a rule's limit must bring that rule's stricter terms
        // with it rather than inheriting the looser ones the original arguments earned.
        approval.ApprovalsRequired = Math.Max(1, approvalsRequired);
        approval.ApproverRole = approverRole;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _audit.WriteAsync(new AuditEntry
        {
            CorrelationId = editor.CorrelationId,
            TenantId = editor.TenantId,
            UserId = editor.UserId,
            Action = "approval.edited",
            Resource = approval.WorkflowExecutionId.ToString(),
            Tool = approval.CapabilityName,
            Risk = approval.Risk,
            Result = "edited",
            ReasonCode = $"approvals_discarded:{votes.Count}",
            TimestampUtc = DateTimeOffset.UtcNow
        }, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Approval {ApprovalId} for {Capability} was edited by {Editor}; {Discarded} approval(s) "
            + "discarded and {Required} now needed.",
            approvalId, approval.CapabilityName, editor.UserId, votes.Count, approval.ApprovalsRequired);

        return Result.Success();
    }

    public async Task<Result<ApprovalDecision>> DecideAsync(
        Guid approvalId, bool approve, string? reason, CallerContext decider, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var approval = await db.Approvals
            .FirstOrDefaultAsync(
                record => record.Id == approvalId && record.TenantId == decider.TenantId, cancellationToken)
            .ConfigureAwait(false);

        if (approval is null)
        {
            // Scoped by tenant, so an approval belonging to another tenant is simply not found
            // rather than found-and-refused, which would confirm the id exists.
            return Error.NotFound("approval.not_found", "No such approval.");
        }

        if (approval.Status != ApprovalStatus.Pending)
        {
            // Deciding twice must not silently overwrite the first decision - the earlier one may
            // already have authorised an execution.
            return Error.Conflict(
                "approval.already_decided",
                $"This approval was already {approval.Status.ToString().ToLowerInvariant()}.");
        }

        if (approval.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            approval.Status = ApprovalStatus.Expired;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            // Expiry is a decision in itself: an approval nobody acted on in time must not become
            // actionable later, when the situation that justified it may no longer hold.
            return Error.Conflict("approval.expired", "This approval request has expired.");
        }

        // Separation of duty lives in the approvals endpoint, which owns the AllowSelfApproval
        // option. Repeating the check here without that option would quietly override a
        // deployment that had deliberately turned it off, so RequestedBy is recorded for the
        // audit trail and the decision is made in one place.

        // A role requirement constrains APPROVING only.
        //
        // Rejecting is the safe direction - nothing happens as a result - and a rule that made a
        // rejection need a particular role would let one stray policy pin a run open until it
        // expired, with nobody, including the requester, able to withdraw it. Found by writing
        // such a rule and then being unable to cancel my own run.
        if (approve
            && approval.ApproverRole is { Length: > 0 } required
            && !decider.Roles.Contains(required, StringComparer.OrdinalIgnoreCase))
        {
            return Error.Forbidden(
                "approval.role_required",
                $"This action must be approved by someone holding the '{required}' role.");
        }

        var recorded = await db.ApprovalVotes
            .Where(vote => vote.ApprovalId == approval.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (recorded.Any(vote =>
                string.Equals(vote.DecidedBy, decider.UserId, StringComparison.OrdinalIgnoreCase)))
        {
            return Error.Conflict(
                "approval.already_voted",
                "You have already decided this request. A second approval must come from someone else.");
        }

        db.ApprovalVotes.Add(new ApprovalVote
        {
            ApprovalId = approval.Id,
            TenantId = approval.TenantId,
            DecidedBy = decider.UserId,
            Approved = approve,
            Reason = reason
        });

        var approvals = recorded.Count(vote => vote.Approved) + (approve ? 1 : 0);
        var granted = approve && approvals >= approval.ApprovalsRequired;

        // A rejection ends it immediately, whatever the required count. Needing two people to
        // permit something but two to refuse it would mean a single objection could be outvoted,
        // which inverts what the second approver is for.
        if (!approve)
        {
            approval.Status = ApprovalStatus.Rejected;
        }
        else if (granted)
        {
            approval.Status = ApprovalStatus.Approved;
        }

        if (!approve || granted)
        {
            approval.DecidedBy = decider.UserId;
            approval.DecisionReason = reason;
            approval.DecidedAt = DateTimeOffset.UtcNow;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException) when (recorded.Count > 0)
        {
            // The unique index caught a second vote from the same person that arrived while this
            // one was in flight. The read above cannot see it; the constraint can.
            return Error.Conflict(
                "approval.already_voted",
                "You have already decided this request. A second approval must come from someone else.");
        }

        // The decision itself is audited, separately from the execution it may later authorise,
        // so the record shows who permitted the action and not only that it happened.
        await _audit.WriteAsync(new AuditEntry
        {
            CorrelationId = decider.CorrelationId,
            TenantId = decider.TenantId,
            UserId = decider.UserId,
            Action = !approve ? "approval.rejected"
                : granted ? "approval.granted"
                : "approval.vote_recorded",
            Resource = approval.WorkflowExecutionId.ToString(),
            Tool = approval.CapabilityName,
            Risk = approval.Risk,
            Result = !approve ? "rejected" : granted ? "approved" : "partial",
            TimestampUtc = DateTimeOffset.UtcNow
        }, cancellationToken).ConfigureAwait(false);

        var outstanding = Math.Max(0, approval.ApprovalsRequired - approvals);

        _logger.LogInformation(
            "Approval {ApprovalId} for {Capability}: {Decision} by {DecidedBy} "
            + "({Approvals}/{Required} approvals).",
            approvalId,
            approval.CapabilityName,
            !approve ? "rejected" : granted ? "granted" : "approved, still waiting",
            decider.UserId,
            approvals,
            approval.ApprovalsRequired);

        return Result<ApprovalDecision>.Success(
            new ApprovalDecision(approval.Id, approval.WorkflowExecutionId, granted, outstanding));
    }

    /// <summary>
    /// Names the kinds of personal data in the arguments, without repeating any of it.
    ///
    /// The approver needs the arguments themselves - an approval that hid them would be consent to
    /// something unseen - so this warns rather than redacts. Returning the kinds and not the values
    /// keeps the list safe to log, to cache and to put in an API response.
    /// </summary>
    private IReadOnlyList<string>? Describe(string arguments)
    {
        var found = _pii.Find(arguments)
            .Select(match => match.Kind.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return found.Count == 0 ? null : found;
    }
}
