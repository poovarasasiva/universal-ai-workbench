using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

public sealed record A2AMessageRequest
{
    /// <summary>The agent to ask. Must be one whose definition opts in to A2A.</summary>
    [Required, StringLength(64, MinimumLength = 1)]
    public required string Agent { get; init; }

    /// <summary>What it should do.</summary>
    [Required, StringLength(4_000, MinimumLength = 1)]
    public required string Message { get; init; }
}

/// <summary>
/// Agent-to-agent interop: other systems asking this platform's agents to do work.
///
/// <b>What this is.</b> An agent card describing the agents a deployment has opted in, and two
/// endpoints to send one a task and read the result. It is shaped after the published A2A contract
/// - a card at a well-known path, a send, a poll.
///
/// <b>What it is not.</b> There is no A2A SDK for .NET - the package does not exist on nuget.org -
/// so this is written to the published shape rather than against a library, and it has not been
/// exercised against a real A2A client because no reference peer is available here. The
/// authorization is tested; the interoperability is not, and saying otherwise would be inventing
/// evidence. Treat the wire format as unverified until it has met another implementation.
///
/// <b>What is not novel about it.</b> Exposure changes who may ask, never what an agent may do. A
/// task arrives on the same authentication, is authorized by the same permission check, runs on the
/// same queue as any other run, and is subject to the same capability allow-lists, budgets, tenancy
/// and approval gates. There is deliberately no second path into the platform here - the endpoint
/// writes a queue row, exactly as the scheduler and the UI do.
/// </summary>
public static class A2AEndpoints
{
    public static IEndpointRouteBuilder MapA2AEndpoints(this IEndpointRouteBuilder routes)
    {
        // The card is the one anonymous endpoint, and it must be: a client has to be able to read
        // what a server offers and how to authenticate before it has credentials. It describes the
        // service and never the data - agent names, descriptions and the auth scheme, nothing about
        // any tenant.
        routes.MapGet("/.well-known/agent-card.json", CardAsync)
            .WithTags("A2A")
            .WithName("A2AAgentCard")
            .WithSummary("The agents this deployment offers to external clients, and how to authenticate.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimiting.Api);

        var group = routes.MapGroup("/a2a/v1")
            .WithTags("A2A")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapPost("/message:send", SendAsync)
            .WithName("A2ASendMessage")
            .WithSummary("Gives an exposed agent a task and returns the task id to poll.");

        group.MapGet("/tasks/{id:guid}", GetTaskAsync)
            .WithName("A2AGetTask")
            .WithSummary("The state of a task, and its result once it has one.");

        return routes;
    }

    private static IResult CardAsync(
        HttpContext context, AgentRegistry agents, IHostEnvironment environment)
    {
        var exposed = agents.All().Values
            .Where(agent => agent.ExposeViaA2A)
            .Select(agent => new
            {
                id = agent.Name,
                name = agent.Name,
                description = agent.Description,
                version = agent.Version
            })
            .ToList();

        return TypedResults.Ok(new
        {
            name = environment.ApplicationName,
            description = "Agents exposed for agent-to-agent use.",
            version = "1.0",

            // Stated so a client knows what to send before it has tried and failed. Bearer only:
            // every other entrance to this platform authenticates that way, and a second scheme
            // here would be a second thing to get wrong.
            securitySchemes = new
            {
                bearer = new { type = "http", scheme = "bearer", bearerFormat = "JWT" }
            },

            // Empty is a real and correct answer, and the common one: a deployment that has opted
            // no agent in offers nothing, rather than everything it happens to have defined.
            skills = exposed,

            endpoints = new
            {
                send = "/a2a/v1/message:send",
                task = "/a2a/v1/tasks/{id}"
            }
        });
    }

    private static async Task<IResult> SendAsync(
        [FromBody] A2AMessageRequest request,
        HttpContext context,
        AgentRegistry agents,
        WorkbenchDbContext db,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        // The same permission an internal caller needs to start a run. An external client is not a
        // different kind of principal - it is a principal with a token, and the token says what it
        // may do.
        if (!caller.Has(Permissions.WorkflowExecute))
        {
            return Error.Forbidden("a2a.not_authorized", "This token may not run agents.")
                .ToProblem(context);
        }

        var resolved = agents.Resolve(request.Agent);

        // Not found rather than forbidden for an agent that exists but is not exposed. An external
        // client has no business learning which internal agents a deployment has, and a 403 here
        // would answer that question precisely.
        if (!resolved.IsSuccess || !resolved.Value.ExposeViaA2A)
        {
            return Error.NotFound(
                    "a2a.agent_not_found",
                    $"No agent named '{request.Agent}' is available.")
                .ToProblem(context);
        }

        var run = new WorkflowExecution
        {
            TenantId = caller.TenantId,
            WorkflowName = "agent",
            Input = System.Text.Json.JsonSerializer.Serialize(
                new { agent = resolved.Value.Name, goal = request.Message }),
            RequestedBy = caller.UserId,
            RequestedByRoles = string.Join(',', caller.Roles),
            CorrelationId = caller.CorrelationId,
            Status = WorkflowStatus.Pending
        };

        db.WorkflowExecutions.Add(run);
        await db.SaveChangesAsync(cancellationToken);

        runner.Notify();

        // A task id and a state, which is what an A2A client polls on. The run id is the task id:
        // inventing a second identifier would mean two things to correlate in the audit trail for
        // no benefit.
        return TypedResults.Accepted($"/a2a/v1/tasks/{run.Id}", new
        {
            id = run.Id,
            status = new { state = "submitted" },
            correlationId = caller.CorrelationId
        });
    }

    private static async Task<IResult> GetTaskAsync(
        Guid id,
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.WorkflowExecute))
        {
            return Error.Forbidden("a2a.not_authorized", "This token may not read tasks.")
                .ToProblem(context);
        }

        // The tenant filter applies, so a task belonging to another tenant is simply not found
        // rather than found-and-refused.
        var run = await db.WorkflowExecutions
            .AsNoTracking()
            .FirstOrDefaultAsync(record => record.Id == id, cancellationToken);

        if (run is null)
        {
            return Error.NotFound("a2a.task_not_found", "No such task.").ToProblem(context);
        }

        return TypedResults.Ok(new
        {
            id = run.Id,
            status = new { state = State(run.Status) },

            // Present only once there is one. An unfinished task reporting an empty artifact would
            // read as "it produced nothing" rather than "it has not finished".
            artifacts = run.Status == WorkflowStatus.Completed && run.Result is not null
                ? new[] { new { name = "answer", text = run.Result } }
                : null,

            error = run.Error,
            correlationId = caller.CorrelationId
        });
    }

    /// <summary>
    /// This platform's run status as an A2A task state.
    ///
    /// Mapped rather than passed through: the two vocabularies are not the same, and sending our
    /// own words to a client that expects theirs would be interop in name only. A run waiting for a
    /// person becomes input-required, which is the state an A2A client knows how to act on.
    /// </summary>
    private static string State(WorkflowStatus status) => status switch
    {
        WorkflowStatus.Pending => "submitted",
        WorkflowStatus.Running => "working",
        WorkflowStatus.Completed => "completed",
        WorkflowStatus.Failed => "failed",
        WorkflowStatus.Cancelled => "canceled",
        WorkflowStatus.WaitingForApproval => "input-required",
        WorkflowStatus.WaitingForInput => "input-required",
        WorkflowStatus.Paused => "working",
        _ => "unknown"
    };
}
