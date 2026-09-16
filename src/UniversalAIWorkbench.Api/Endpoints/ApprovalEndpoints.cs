using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Api.Infrastructure;
using System.Text.Json;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Application.Capabilities;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

public sealed record ApprovalDecisionRequest
{
    [StringLength(500)]
    public string? Reason { get; init; }

    /// <summary>
    /// Corrected arguments, when the approver wants the action run differently.
    ///
    /// Sending these does not approve anything. They replace the arguments, the terms are
    /// recalculated for them, and every approval recorded so far is discarded - see
    /// <see cref="IApprovalGate.ReviseAsync"/>. Whoever edits then approves as one person, like
    /// anybody else.
    /// </summary>
    [StringLength(8_000)]
    public string? Arguments { get; init; }
}

public static class ApprovalEndpoints
{
    public static IEndpointRouteBuilder MapApprovalEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/approvals")
            .WithTags("Approvals")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapGet("/", GetPendingAsync)
            .WithName("ListPendingApprovals")
            .WithSummary("Lists actions awaiting a human decision.");

        routes.MapPost("/api/workflows/{id:guid}/approve", ApproveAsync)
            .WithTags("Approvals")
            .WithName("ApproveWorkflowAction")
            .WithSummary("Approves the pending action for a run and resumes it.")
            .RequireRateLimiting(RateLimiting.Api);

        routes.MapPost("/api/workflows/{id:guid}/reject", RejectAsync)
            .WithTags("Approvals")
            .WithName("RejectWorkflowAction")
            .WithSummary("Rejects the pending action for a run.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    /// <summary>
    /// The approval queue. Shows the action, its risk, the exact arguments that will execute, and
    /// the stated reason - everything a person needs to decide, and nothing that requires them to
    /// trust a summary of what will happen.
    /// </summary>
    private static async Task<IResult> GetPendingAsync(
        HttpContext context,
        IApprovalService approvals,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.HighRiskExecute))
        {
            // Approving is itself a privileged act. Someone who could not perform the action must
            // not be able to authorise it either, or the approval gate becomes a way around the
            // permission it is supposed to reinforce.
            return Error.Forbidden("approval.not_authorized", "You may not review approvals.")
                .ToProblem(context);
        }

        var pending = await approvals.GetPendingAsync(caller.TenantId, cancellationToken);

        return TypedResults.Ok(new { approvals = pending, correlationId = caller.CorrelationId });
    }

    private static Task<IResult> ApproveAsync(
        Guid id,
        [FromBody] ApprovalDecisionRequest request,
        HttpContext context,
        IApprovalService approvals,
        IApprovalGate gate,
        CapabilityRegistry registry,
        CapabilityPolicyEvaluator policy,
        WorkbenchDbContext db,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IOptionsMonitor<ApprovalOptions> approvalOptions,
        IHostEnvironment environment,
        CancellationToken cancellationToken) =>
        DecideAsync(id, approve: true, request, context, approvals, gate, registry, policy, db, runner,
            tenantProvider, approvalOptions, environment, cancellationToken);

    private static Task<IResult> RejectAsync(
        Guid id,
        [FromBody] ApprovalDecisionRequest request,
        HttpContext context,
        IApprovalService approvals,
        IApprovalGate gate,
        CapabilityRegistry registry,
        CapabilityPolicyEvaluator policy,
        WorkbenchDbContext db,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IOptionsMonitor<ApprovalOptions> approvalOptions,
        IHostEnvironment environment,
        CancellationToken cancellationToken) =>
        DecideAsync(id, approve: false, request, context, approvals, gate, registry, policy, db, runner,
            tenantProvider, approvalOptions, environment, cancellationToken);

    /// <summary>
    /// Replaces a pending approval's arguments with an approver's corrected version.
    ///
    /// Three things have to be true for this to be safe, and each is easy to get wrong:
    ///
    /// The edit must not approve anything. An approver who can edit and approve in one step can
    /// move an action past the threshold that gated it - raise an amount above a rule's limit and
    /// authorise it in the same click - so this records the edit and returns, leaving the request
    /// pending.
    ///
    /// The terms must be recomputed against the new arguments. They are what the policy rules read,
    /// so an edit can legitimately make an action need two approvers when it needed one. Inheriting
    /// the terms the original arguments earned would let the edit buy a weaker gate.
    ///
    /// Approvals already given must be discarded, which <see cref="IApprovalGate.ReviseAsync"/>
    /// does. Consent was to particular arguments; these are not those arguments.
    /// </summary>
    private static async Task<IResult> ReviseAsync(
        Approval pending,
        string arguments,
        CallerContext caller,
        HttpContext context,
        CapabilityRegistry registry,
        CapabilityPolicyEvaluator policy,
        IApprovalGate gate,
        CancellationToken cancellationToken)
    {
        JsonElement parsed;

        try
        {
            parsed = JsonDocument.Parse(arguments).RootElement.Clone();
        }
        catch (JsonException ex)
        {
            return Error.Validation(
                    "approval.arguments_invalid",
                    $"Those arguments are not valid JSON: {ex.Message}")
                .ToProblem(context);
        }

        if (parsed.ValueKind != JsonValueKind.Object)
        {
            return Error.Validation(
                    "approval.arguments_invalid",
                    "Arguments must be a JSON object, like {\"orderCode\": \"ORD-1005\"}.")
                .ToProblem(context);
        }

        var resolved = registry.Resolve(pending.CapabilityName);

        if (!resolved.IsSuccess)
        {
            return resolved.Error!.ToProblem(context);
        }

        // Re-evaluated against what will now run. This is the step that stops an edit being a way
        // round a rule.
        var decision = await policy.EvaluateAsync(
            resolved.Value.Descriptor, caller, parsed, cancellationToken);

        if (!decision.IsSuccess)
        {
            return decision.Error!.ToProblem(context);
        }

        if (decision.Value.Effect == PolicyEffect.Deny)
        {
            return Error.Forbidden(
                    "approval.edit_denied",
                    "A policy rule refuses the action with those arguments, so the edit was not saved.")
                .ToProblem(context);
        }

        var revised = await gate.ReviseAsync(
            pending.Id,
            ArgumentsHasher.Canonicalise(parsed),
            ArgumentsHasher.Hash(parsed),
            decision.Value.ApprovalsRequired,
            decision.Value.ApproverRole,
            caller,
            cancellationToken);

        if (!revised.IsSuccess)
        {
            return revised.Error!.ToProblem(context);
        }

        return TypedResults.Ok(new
        {
            workflowId = pending.WorkflowExecutionId,
            approvalId = pending.Id,
            decision = "edited",
            approvalsRequired = decision.Value.ApprovalsRequired,
            approverRole = decision.Value.ApproverRole,
            message =
                "Arguments updated. Any approvals already given were discarded, because they were "
                + $"agreement to the previous ones. {decision.Value.ApprovalsRequired} approval"
                + (decision.Value.ApprovalsRequired == 1 ? "" : "s")
                + " now needed, and you can be one of them.",
            correlationId = caller.CorrelationId
        });
    }

    private static async Task<IResult> DecideAsync(
        Guid workflowId,
        bool approve,
        ApprovalDecisionRequest request,
        HttpContext context,
        IApprovalService approvals,
        IApprovalGate gate,
        CapabilityRegistry registry,
        CapabilityPolicyEvaluator policy,
        WorkbenchDbContext db,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IOptionsMonitor<ApprovalOptions> approvalOptions,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.HighRiskExecute))
        {
            return Error.Forbidden("approval.not_authorized", "You may not decide approvals.")
                .ToProblem(context);
        }

        var execution = await db.WorkflowExecutions
            .FirstOrDefaultAsync(record => record.Id == workflowId, cancellationToken);

        if (execution is null)
        {
            return Error.NotFound("workflow.not_found", "No such workflow run.").ToProblem(context);
        }

        var pending = await db.Approvals
            .Where(record => record.WorkflowExecutionId == workflowId
                && record.Status == ApprovalStatus.Pending)
            .OrderBy(record => record.RequestedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (pending is null)
        {
            return Error.NotFound("approval.none_pending", "That run has no pending approval.")
                .ToProblem(context);
        }

        // Separation of duty. Holding highrisk.execute says you may approve; it does not say you
        // may approve your own request. The gate exists so a second person sees the exact
        // arguments before anything irreversible happens, and one person doing both halves is the
        // gate approving itself.
        //
        // Applies to approving only. Rejecting your own request is withdrawing it, which needs no
        // second person - and refusing that would leave a requester unable to stop their own run.
        if (approve
            && !approvalOptions.CurrentValue.AllowSelfApproval
            && string.Equals(execution.RequestedBy, caller.UserId, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Forbidden(
                    "approval.self_approval_denied",
                    "You requested this action, so you may not also approve it. Someone else with "
                    + "permission to approve must decide. You can still reject it, which withdraws "
                    + "your own request.")
                .ToProblem(context);
        }

        // An edit, if one came with this request. Handled before the decision, and instead of it.
        if (approve && request.Arguments is { Length: > 0 })
        {
            return await ReviseAsync(
                pending, request.Arguments, caller, context, registry, policy, gate, cancellationToken);
        }

        var decision = await approvals.DecideAsync(
            pending.Id, approve, request.Reason, caller, cancellationToken);

        if (!decision.IsSuccess)
        {
            return decision.Error!.ToProblem(context);
        }

        if (!approve)
        {
            execution.Status = WorkflowStatus.Cancelled;
            execution.StopReason = WorkflowStopReason.Approver;
            execution.CompletedAt = DateTimeOffset.UtcNow;
            execution.Error = "The requested action was rejected by a reviewer. Nothing was changed.";
            await db.SaveChangesAsync(cancellationToken);

            return TypedResults.Ok(new
            {
                workflowId,
                approvalId = pending.Id,
                decision = "rejected",
                status = WorkflowStatus.Cancelled.ToString(),
                correlationId = caller.CorrelationId
            });
        }

        // An approval that is not yet the last one records the decision and stops here.
        //
        // This is the whole of "two approvers" as far as the effect is concerned: resuming on the
        // first approval would run the action with one signature and leave a policy screen saying
        // two were required. The run stays suspended, and the queue still shows the request -
        // now needing one fewer person.
        if (decision.Value.Outstanding > 0)
        {
            return TypedResults.Ok(new
            {
                workflowId,
                approvalId = pending.Id,
                decision = "approved",
                outstanding = decision.Value.Outstanding,
                status = execution.Status.ToString(),
                message =
                    $"Recorded. {decision.Value.Outstanding} further approval"
                    + (decision.Value.Outstanding == 1 ? "" : "s")
                    + " from someone else still needed before this runs.",
                correlationId = caller.CorrelationId
            });
        }

        // Re-run the workflow. On the second pass the capability layer finds the recorded grant
        // for these exact arguments and proceeds.
        //
        // The run resumes under the ORIGINAL requester's identity, not the approver's. The
        // approver authorised the action; they did not become the person performing it, and
        // running under their identity would silently widen what the rest of the workflow could do.
        var originalCaller = caller with { UserId = execution.RequestedBy };

        execution.Status = WorkflowStatus.Pending;

        // Released back to the queue as well as re-queued: a suspended run still carries the claim
        // of whichever worker parked it, and a row nobody can claim is a row nobody will run.
        execution.ClaimedBy = null;
        execution.LeaseExpiresAt = null;
        await db.SaveChangesAsync(cancellationToken);

        runner.Notify();

        return TypedResults.Accepted($"/api/workflows/{workflowId}", new
        {
            workflowId,
            approvalId = pending.Id,
            decision = "approved",
            status = WorkflowStatus.Pending.ToString(),
            note = "The run has been resumed and will perform the approved action.",
            correlationId = caller.CorrelationId
        });
    }
}
