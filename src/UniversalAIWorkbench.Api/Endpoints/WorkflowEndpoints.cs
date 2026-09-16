using System.Text.Json;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Domain.Security;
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

/// <summary>An answer to the question a paused run asked.</summary>
public sealed record WorkflowAnswerRequest
{
    /// <summary>
    /// What the person said.
    ///
    /// Bounded because it goes into a model prompt: an unbounded answer is a way to push the rest
    /// of the run's context out of the window, which would make the agent forget the task it was
    /// answering a question about.
    /// </summary>
    [Required, StringLength(2_000, MinimumLength = 1)]
    public string Answer { get; init; } = string.Empty;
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

        group.MapGet("/", ListAsync)
            .WithName("ListWorkflowRuns")
            .WithSummary("Recent runs for the caller's tenant.")
            .RequireRateLimiting(RateLimiting.Api);

        // Before the {id} route. Both are GETs under the same group, and although the id is
        // constrained to a guid - so "definitions" could never match it - relying on that is a
        // fragile way to order routes.
        group.MapGet("/definitions", GetDefinitions)
            .WithName("ListWorkflows")
            .WithSummary("Workflows the caller is permitted to start.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetWorkflow")
            .WithSummary("Returns the status and safe execution metadata for a run.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapGet("/{id:guid}/stream", StreamAsync)
            .WithName("StreamWorkflow")
            .WithSummary("Streams a run's journal: what already happened, then what happens next.")
            // Deliberately not rate limited the way the polling endpoints are. One long-lived
            // connection per watcher is the thing that replaces repeated polling, and throttling
            // it would push clients back to the behaviour it exists to remove.
            .RequireRateLimiting(RateLimiting.Api);

        group.MapPost("/{id:guid}/pause", PauseAsync)
            .WithName("PauseWorkflow")
            .WithSummary("Stops a run without losing it. It continues from its checkpoint on resume.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapPost("/{id:guid}/resume", ResumeAsync)
            .WithName("ResumeWorkflow")
            .WithSummary("Returns a paused run to the queue.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapPost("/{id:guid}/answer", AnswerAsync)
            .WithName("AnswerWorkflowQuestion")
            .WithSummary("Answers the question a paused run asked, and lets it continue.");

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
            // The router answers with a workflow name it has already checked against the catalog,
            // so there is nothing left to map. The switch that used to live here translated an enum
            // of intents into workflow names and was free to disagree with the workflows that
            // actually existed - CustomerInvestigation pointed at order-status, DataAnalysis at
            // general-assistant, and nothing would have noticed a rename.
            var intent = await intentRouter.ClassifyAsync(request.Input, caller, cancellationToken);

            if (!intent.IsSuccess)
            {
                return intent.Error!.ToProblem(context);
            }

            workflowName = intent.Value.Workflow;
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
            cancellationToken,
            caller.Roles);

        // The run is already durable - it is a row. This only wakes a worker so it starts now
        // rather than at the next poll.
        runner.Notify();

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

            // Why it stopped, when it stopped short. Status says a run ended; this says who ended
            // it - an approver rejecting an action and a requester cancelling their own produce
            // the same status and are not the same event.
            stopReason = execution.StopReason.ToString(),

            correlationId = execution.CorrelationId,
            startedAt = execution.StartedAt,
            completedAt = execution.CompletedAt,
            abandoned = execution.Abandoned,
            stepCount = execution.StepCount,
            currentStep = execution.Steps
                .OrderByDescending(step => step.Sequence)
                .Select(step => step.Name)
                .FirstOrDefault(),
            toolCallCount = execution.ToolCallCount,

            // Null when the provider reported no usage. Not folded to zero: a run whose cost is
            // unknown and a run that cost nothing are different facts.
            inputTokens = execution.InputTokens,
            outputTokens = execution.OutputTokens,

            steps = execution.Steps
                .OrderBy(step => step.Sequence)
                .Select(step => new
                {
                    step.Sequence,
                    step.Actor,
                    step.Name,
                    step.Status,
                    step.Summary,
                    step.DurationMs,
                    step.InputTokens,
                    step.OutputTokens
                }),

            // What produced this answer: the agents that ran, a hash of the exact instructions each
            // was given, the model behind every role used, and the index version consulted.
            //
            // Null on runs that recorded none, which includes every run from before this existed.
            // Null means "not recorded" and must not be read as "nothing ran".
            provenance = RunProvenance.FromJson(execution.Provenance),

            result = execution.Result,
            error = execution.Error
        });
    }

    /// <summary>
    /// Streams a run's journal: everything that has already happened, then everything that happens
    /// next.
    ///
    /// Replay first, then tail. A client that connects halfway through a run, or reconnects after a
    /// dropped connection, must not be shown a run that appears to start in the middle - so it
    /// sends the last sequence it saw as Last-Event-ID and receives exactly what it missed.
    ///
    /// The tail polls the database rather than subscribing to a broker. That is a deliberate
    /// limit, not an oversight: a broker would be a second piece of infrastructure to run, and the
    /// constraint this platform is built under is that it stays laptop-runnable and free. A poll
    /// against an indexed integer column, for the handful of clients watching a run, costs less
    /// than the thing that would replace it.
    /// </summary>
    private static async Task StreamAsync(
        Guid id,
        HttpContext context,
        IRunJournal journal,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        // Checked before a single byte of the stream is written, so an unknown run is an ordinary
        // 404 rather than an error smuggled into a stream the client has begun reading. The global
        // tenant filter means another tenant's run is simply not found.
        var exists = await db.WorkflowExecutions
            .AnyAsync(execution => execution.Id == id, cancellationToken);

        if (!exists)
        {
            await Error.NotFound("workflow.not_found", "No such workflow run.")
                .ToProblem(context).ExecuteAsync(context);

            return;
        }

        context.Response.Headers.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        // Disables response buffering in reverse proxies that would otherwise defeat streaming.
        context.Response.Headers["X-Accel-Buffering"] = "no";

        // A reconnecting client tells us where it got to. Anything unparseable starts from the
        // beginning, which replays rather than skips - the safe direction when a cursor is in doubt.
        var after = int.TryParse(
            context.Request.Headers["Last-Event-ID"].ToString(), out var parsed) && parsed > 0
            ? parsed
            : 0;

        var idle = TimeSpan.FromMilliseconds(750);

        while (!cancellationToken.IsCancellationRequested)
        {
            var entries = await journal.ReadAsync(id, after, cancellationToken);

            foreach (var entry in entries)
            {
                after = entry.Sequence;

                await WriteEventAsync(context, entry, cancellationToken);

                if (IsTerminal(entry.Type))
                {
                    // The run is over and the journal is append-only, so nothing more will arrive.
                    // Ending the response beats leaving a connection open on a finished run.
                    return;
                }
            }

            await Task.Delay(idle, cancellationToken);
        }
    }

    private static bool IsTerminal(RunEventType type) =>
        type is RunEventType.RunCompleted or RunEventType.RunFailed or RunEventType.RunCancelled;

    private static async Task WriteEventAsync(
        HttpContext context, RunJournalEntry entry, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            sequence = entry.Sequence,
            type = entry.Type.ToString(),
            name = entry.Name,
            metadata = entry.Metadata,
            traceCorrelationId = entry.TraceCorrelationId,
            at = entry.At
        });

        // The id line is what makes Last-Event-ID work: browsers send back the last one they saw,
        // with no code on the page to remember it.
        await context.Response.WriteAsync($"id: {entry.Sequence}\n", cancellationToken);
        await context.Response.WriteAsync("event: run\n", cancellationToken);
        await context.Response.WriteAsync($"data: {payload}\n\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// Stops a run without losing it.
    ///
    /// Different from cancel, which is terminal. A paused run keeps its checkpoint, so resuming
    /// continues from the last completed step rather than starting again - without that, the only
    /// way to stop a long run for an hour would be to throw it away.
    ///
    /// The status is written first and the worker cancelled second. A worker that stopped before
    /// the row said Paused would arrive at the cancellation path and mark the run Cancelled, which
    /// is exactly the outcome pausing exists to avoid.
    /// </summary>
    private static async Task<IResult> PauseAsync(
        Guid id,
        HttpContext context,
        IWorkflowStateStore stateStore,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!await stateStore.TryPauseAsync(id, cancellationToken))
        {
            return Error.Conflict(
                    "workflow.not_pausable",
                    "Only a run that is pending or running can be paused.")
                .ToProblem(context);
        }

        // Stops the in-flight work if a worker holds it. The row already says Paused, so the
        // worker's cancellation path leaves the status alone.
        runner.TryCancel(id);

        return TypedResults.Accepted($"/api/workflows/{id}", new { workflowId = id, status = "Paused" });
    }

    /// <summary>
    /// Returns a paused run to the queue.
    ///
    /// It continues from its checkpoint, so the steps that already succeeded are not repeated -
    /// the same machinery that makes a killed process resume rather than restart.
    /// </summary>
    private static async Task<IResult> ResumeAsync(
        Guid id,
        HttpContext context,
        IWorkflowStateStore stateStore,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!await stateStore.TryResumeAsync(id, cancellationToken))
        {
            return Error.Conflict("workflow.not_paused", "That run is not paused.")
                .ToProblem(context);
        }

        // The row is the queue, so this only shortens the delay before a worker notices.
        runner.Notify();

        return TypedResults.Accepted($"/api/workflows/{id}", new { workflowId = id, status = "Pending" });
    }

    /// <summary>
    /// Answers the question a run asked, and puts it back on the queue.
    ///
    /// <b>Only the person who started the run may answer it.</b> That is not politeness about
    /// whose run it is: the answer is appended to the input of a run executing under the
    /// requester's permissions, so anyone else who could answer would have a way to put chosen
    /// text into another person's model context and have it acted on with their access. The
    /// question is also, by construction, for something only they know.
    ///
    /// A colleague who does know the answer tells the requester, who answers. That is a worse
    /// workflow and a much better boundary.
    /// </summary>
    private static async Task<IResult> AnswerAsync(
        Guid id,
        [FromBody] WorkflowAnswerRequest request,
        HttpContext context,
        WorkbenchDbContext db,
        IBackgroundWorkflowRunner runner,
        IAuditSink audit,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var run = await db.WorkflowExecutions
            .FirstOrDefaultAsync(record => record.Id == id, cancellationToken);

        if (run is null)
        {
            return Error.NotFound("workflow.not_found", "No such workflow run.").ToProblem(context);
        }

        if (run.Status != WorkflowStatus.WaitingForInput || run.PendingQuestion is null)
        {
            return Error.Conflict(
                    "workflow.not_waiting_for_input", "That run is not waiting for an answer.")
                .ToProblem(context);
        }

        if (!string.Equals(run.RequestedBy, caller.UserId, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Forbidden(
                    "workflow.not_your_question",
                    "Only the person who started this run can answer its questions.")
                .ToProblem(context);
        }

        run.Answer = request.Answer.Trim();
        run.AnsweredBy = caller.UserId;
        run.AnsweredAt = DateTimeOffset.UtcNow;

        // Back to Pending, and released, so any worker can pick it up - the one that parked it
        // may be long gone.
        run.Status = WorkflowStatus.Pending;
        run.ClaimedBy = null;
        run.LeaseExpiresAt = null;

        await db.SaveChangesAsync(cancellationToken);

        // Audited because the answer becomes part of how the run reached its conclusion. A
        // record showing the agent asking, and then a decision, with nobody having answered,
        // describes something that did not happen.
        await audit.WriteAsync(
            new AuditEntry
            {
                CorrelationId = caller.CorrelationId,
                TenantId = caller.TenantId,
                UserId = caller.UserId,
                Action = "workflow.question_answered",
                Resource = id.ToString(),
                Risk = RiskLevel.Read,
                Result = "answered",
                TimestampUtc = DateTimeOffset.UtcNow,
            },
            cancellationToken);

        runner.Notify();

        return TypedResults.Accepted(
            $"/api/workflows/{id}",
            new { workflowId = id, status = "Pending", answered = true });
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
    /// <summary>
    /// Recent runs for the tenant.
    ///
    /// The page that starts workflows had no way to find one afterwards, which is a contradiction
    /// at the centre of a feature whose premise is that a run survives the browser closing: state
    /// was persisted and then unreachable unless somebody kept the URL.
    ///
    /// Tenant-scoped by the global query filter rather than by a Where clause here, so a missing
    /// filter is impossible rather than merely unlikely.
    /// </summary>
    private static async Task<IResult> ListAsync(
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        [FromQuery] string? status,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        // Bounded regardless of what the caller asks for: an unbounded list over a table that
        // grows with every run is an expensive query one query string away.
        var take = Math.Clamp(limit ?? 25, 1, 100);

        var query = db.WorkflowExecutions.AsNoTracking();

        // "active" is the filter people actually want - what is happening now - and it spans three
        // statuses, so asking for it by name is kinder than asking for the set.
        if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(run =>
                run.Status == WorkflowStatus.Pending
                || run.Status == WorkflowStatus.Running
                || run.Status == WorkflowStatus.WaitingForApproval);
        }
        else if (!string.IsNullOrWhiteSpace(status)
                 && Enum.TryParse<WorkflowStatus>(status, ignoreCase: true, out var parsed))
        {
            query = query.Where(run => run.Status == parsed);
        }

        var runs = await query
            .OrderByDescending(run => run.CreatedAt)
            .Take(take)
            .Select(run => new
            {
                run.Id,
                workflow = run.WorkflowName,
                status = run.Status.ToString(),
                stopReason = run.StopReason.ToString(),
                run.RequestedBy,
                run.CreatedAt,
                run.StartedAt,
                run.CompletedAt,
                run.Abandoned,
                run.StepCount,
                run.ToolCallCount,
                // Truncated: enough to recognise which run this was, not the whole prompt. A list
                // is scanned, and a paragraph per row makes it unscannable.
                input = run.Input.Length > 120 ? run.Input.Substring(0, 120) + "..." : run.Input,
                // The error only. The result can be long, and anyone who wants it opens the run.
                run.Error,
            })
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new { runs, correlationId = caller.CorrelationId });
    }

    /// <summary>
    /// The workflows this caller can start.
    ///
    /// Exists because the UI was carrying its own hard-coded list, which had already drifted: the
    /// deep-research workflow shipped, was registered, worked - and was invisible, because nobody
    /// remembered to add a line to a dropdown in another project. A list derived from the registry
    /// cannot drift.
    ///
    /// Filtered by permission, like the capability listing beside it. Offering a workflow that
    /// would be refused on submission is a worse experience than not offering it, and it leaks
    /// which workflows exist to a caller who cannot use them.
    /// </summary>
    private static IResult GetDefinitions(
        HttpContext context,
        WorkflowRegistry registry,
        IHostEnvironment environment)
    {
        var caller = CallerContextResolver.Resolve(context, environment);

        var workflows = registry.Definitions
            .Where(definition => caller.Has(definition.RequiredPermission))
            .Select(definition => new
            {
                definition.Name,
                definition.Description,
                definition.RequiredPermission,
                definition.SupportsHumanApproval,
                capabilities = definition.RequiredCapabilities.OrderBy(name => name, StringComparer.Ordinal),
            })
            .OrderBy(definition => definition.Name, StringComparer.Ordinal)
            .ToList();

        return TypedResults.Ok(new { workflows, correlationId = caller.CorrelationId });
    }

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
}
