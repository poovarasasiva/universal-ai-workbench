using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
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
    private readonly ILogger<ApprovalStore> _logger;

    public ApprovalStore(
        IDbContextFactory<WorkbenchDbContext> factory,
        IAuditSink audit,
        ILogger<ApprovalStore> logger)
    {
        _factory = factory;
        _audit = audit;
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
                record.ExpiresAt))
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

        approval.Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        approval.DecidedBy = decider.UserId;
        approval.DecisionReason = reason;
        approval.DecidedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // The decision itself is audited, separately from the execution it may later authorise,
        // so the record shows who permitted the action and not only that it happened.
        await _audit.WriteAsync(new AuditEntry
        {
            CorrelationId = decider.CorrelationId,
            TenantId = decider.TenantId,
            UserId = decider.UserId,
            Action = approve ? "approval.granted" : "approval.rejected",
            Resource = approval.WorkflowExecutionId.ToString(),
            Tool = approval.CapabilityName,
            Risk = approval.Risk,
            Result = approve ? "approved" : "rejected",
            TimestampUtc = DateTimeOffset.UtcNow
        }, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Approval {ApprovalId} for {Capability} was {Decision} by {DecidedBy}.",
            approvalId, approval.CapabilityName, approve ? "approved" : "rejected", decider.UserId);

        return Result<ApprovalDecision>.Success(
            new ApprovalDecision(approval.Id, approval.WorkflowExecutionId, approve));
    }
}
