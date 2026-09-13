using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

public sealed record StartWorkflowRequest
{
    [Required]
    [StringLength(8_000, MinimumLength = 2)]
    public required string Input { get; init; }

    /// <summary>Explicit workflow name. When omitted the intent router chooses one.</summary>
    public string? Workflow { get; init; }
}

public static class WorkflowEndpoints
{
    public static IEndpointRouteBuilder MapWorkflowEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/workflows").WithTags("Workflows");

        // Only STARTING a run draws on the expensive budget. Status reads and cancellation use the
        // cheap policy, because they cost a database round trip rather than a multi-agent run.
        //
        // Sharing one bucket across all three was a real defect: this API returns 202 and requires
        // the client to poll, so charging each poll from the start-a-workflow budget throttles a
        // client out of observing the very run it just started. A limit must not punish the
        // behaviour the API design forces on its callers.
        group.MapPost("/", StartAsync)
            .WithName("StartWorkflow")
            .WithSummary("Starts a workflow. Returns 202 with an id to poll.")
            .RequireRateLimiting(RateLimiting.Workflows);

        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetWorkflow")
            .WithSummary("Returns the status and safe execution metadata for a run.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapPost("/{id:guid}/cancel", CancelAsync)
            .WithName("CancelWorkflow")
            .WithSummary("Requests cancellation of a running workflow.")
            // Cancellation must stay reachable. Throttling a caller out of stopping a runaway run
            // is the opposite of what a limit is for.
            .RequireRateLimiting(RateLimiting.Api);

        routes.MapGet("/api/capabilities", GetCapabilities)
            .WithTags("Capabilities")
            .WithName("ListCapabilities")
            .WithSummary("Lists the capabilities available to the caller.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    /// <summary>
    /// Accepts the request and returns immediately.
    ///
    /// A multi-agent run takes minutes, which is far longer than any sensible HTTP timeout, so the
    /// work is handed to a background runner and the caller polls. Holding the request open would
    /// also tie the run to one connection, losing it if the client disconnects.
    /// </summary>
    private static async Task<IResult> StartAsync(
        [FromBody] StartWorkflowRequest request,
        HttpContext context,
        IntentRouter intentRouter,
        WorkflowRegistry registry,
        IWorkflowStateStore stateStore,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        string workflowName;

        if (!string.IsNullOrWhiteSpace(request.Workflow))
        {
            workflowName = request.Workflow;
        }
        else
        {
            var intent = await intentRouter.ClassifyAsync(request.Input, cancellationToken);
            workflowName = MapIntent(intent.IsSuccess ? intent.Value.Intent : RequestIntent.GeneralQuestion);
        }

        var resolved = registry.Resolve(workflowName);
        if (!resolved.IsSuccess)
        {
            return resolved.Error!.ToProblem(context);
        }

        var executionId = await stateStore.CreateAsync(
            caller.TenantId,
            workflowName,
            caller.CorrelationId,
            caller.UserId,
            request.Input,
            cancellationToken);

        runner.Enqueue(workflowName, request.Input, caller, executionId);

        return TypedResults.Accepted($"/api/workflows/{executionId}", new
        {
            workflowId = executionId,
            workflow = workflowName,
            status = WorkflowStatus.Pending.ToString(),
            correlationId = caller.CorrelationId
        });
    }

    /// <summary>
    /// Returns execution metadata only. Step records carry an actor, a name and a short summary -
    /// never model reasoning, which the response contract deliberately excludes.
    /// </summary>
    private static async Task<IResult> GetAsync(
        Guid id,
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        // The tenant query filter means another tenant run is simply not found, rather than
        // found-and-refused, which would confirm that the id exists.
        var execution = await db.WorkflowExecutions
            .AsNoTracking()
            .Include(record => record.Steps)
            .FirstOrDefaultAsync(record => record.Id == id, cancellationToken);

        if (execution is null)
        {
            return Error.NotFound("workflow.not_found", "No such workflow run.").ToProblem(context);
        }

        return TypedResults.Ok(new
        {
            workflowId = execution.Id,
            workflow = execution.WorkflowName,
            status = execution.Status.ToString(),
            correlationId = execution.CorrelationId,
            startedAt = execution.StartedAt,
            completedAt = execution.CompletedAt,
            stepCount = execution.StepCount,
            currentStep = execution.Steps
                .OrderByDescending(step => step.Sequence)
                .Select(step => step.Name)
                .FirstOrDefault(),
            steps = execution.Steps
                .OrderBy(step => step.Sequence)
                .Select(step => new
                {
                    step.Sequence,
                    step.Actor,
                    step.Name,
                    step.Status,
                    step.Summary,
                    step.DurationMs
                }),
            result = execution.Result,
            error = execution.Error
        });
    }

    private static IResult CancelAsync(
        Guid id,
        HttpContext context,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IHostEnvironment environment)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        return runner.TryCancel(id)
            ? TypedResults.Accepted($"/api/workflows/{id}")
            : Error.NotFound("workflow.not_running", "That workflow is not currently running.")
                .ToProblem(context);
    }

    /// <summary>
    /// Lists only what this caller may actually use, so the surface a client sees matches the
    /// surface the authorization pipeline would permit.
    /// </summary>
    private static IResult GetCapabilities(
        HttpContext context,
        Application.Capabilities.CapabilityRegistry registry,
        IHostEnvironment environment)
    {
        var caller = CallerContextResolver.Resolve(context, environment);

        var capabilities = registry.Descriptors
            .Where(descriptor => caller.Has(descriptor.RequiredPermission))
            .Select(descriptor => new
            {
                descriptor.Name,
                descriptor.Description,
                risk = descriptor.Risk.ToString(),
                isWrite = descriptor.IsWrite,
                requiresApproval = descriptor.Risk >= Domain.Security.RiskLevel.HighRiskWrite
            });

        return TypedResults.Ok(capabilities);
    }

    private static string MapIntent(RequestIntent intent) => intent switch
    {
        RequestIntent.IncidentInvestigation => "incident-investigation",
        RequestIntent.KnowledgeQuestion => "knowledge-rag",
        RequestIntent.OrderStatus => "order-status",
        RequestIntent.CustomerInvestigation => "order-status",
        _ => "general-assistant"
    };
}
