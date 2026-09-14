using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

public sealed record ApprovalDecisionRequest
{
    [StringLength(500)]
    public string? Reason { get; init; }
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
        WorkbenchDbContext db,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken) =>
        DecideAsync(id, approve: true, request, context, approvals, db, runner, tenantProvider,
            environment, cancellationToken);

    private static Task<IResult> RejectAsync(
        Guid id,
        [FromBody] ApprovalDecisionRequest request,
        HttpContext context,
        IApprovalService approvals,
        WorkbenchDbContext db,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken) =>
        DecideAsync(id, approve: false, request, context, approvals, db, runner, tenantProvider,
            environment, cancellationToken);

    private static async Task<IResult> DecideAsync(
        Guid workflowId,
        bool approve,
        ApprovalDecisionRequest request,
        HttpContext context,
        IApprovalService approvals,
        WorkbenchDbContext db,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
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
