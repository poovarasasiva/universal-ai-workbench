using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Application.Audit;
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
    private readonly ILogger<ApprovalStore> _logger;

    public ApprovalStore(
        IDbContextFactory<WorkbenchDbContext> factory,
        IAuditSink audit,
        IOptionsMonitor<ApprovalOptions> options,
        ILogger<ApprovalStore> logger)
    {
        _factory = factory;
        _audit = audit;
        _options = options;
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
                record.Arguments,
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
                record.ApproverRole))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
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
}
