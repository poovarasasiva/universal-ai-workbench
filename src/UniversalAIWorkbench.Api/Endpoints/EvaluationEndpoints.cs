using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using UniversalAIWorkbench.Api.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.AI.Evaluation;
using UniversalAIWorkbench.Application.Quotas;
using UniversalAIWorkbench.Application.Evaluation;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// Stored evaluation runs, and what changed between two of them.
///
/// A score used to be a number a test printed and then lost. "Is this prompt better than the one we
/// had?" could only be answered from memory, and comparing two changes meant comparing two people's
/// recollections of two console outputs.
///
/// Reading runs needs <c>admin.manage</c>. A run records which model and which prompt a deployment
/// is using and how well they work, which is operational detail rather than something every
/// authenticated caller should see.
/// </summary>
public static class EvaluationEndpoints
{
    public static IEndpointRouteBuilder MapEvaluationEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/evals")
            .WithTags("Evaluation")
            .RequireAuthorization();

        group.MapGet("/", ListAsync)
            .WithName("ListEvaluationRuns")
            .WithSummary("Recent evaluation runs, newest first.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetEvaluationRun")
            .WithSummary("One run's conditions and per-case results.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapPost("/runs", StartAsync)
            .WithName("StartEvaluationRun")
            .WithSummary("Runs a dataset against this deployment and stores the result.")
            // The workflows limiter, not the API one: a run is a dataset's worth of model calls,
            // and limiting it as though it were a cheap read lets the expensive path in through the
            // cheap door.
            .RequireRateLimiting(RateLimiting.Workflows);

        group.MapGet("/compare", CompareAsync)
            .WithName("CompareEvaluationRuns")
            .WithSummary("What moved between two runs, and whether they are comparable at all.")
            .RequireRateLimiting(RateLimiting.Api);

        return group;
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        IEvaluationStore evaluations,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken,
        string? dataset = null,
        int limit = 25)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden(
                    "evals.not_authorized",
                    "Reading evaluation runs requires admin.manage: a run records which model and "
                    + "prompt this deployment uses and how well they work.")
                .ToProblem(context);
        }

        var runs = await evaluations.ListAsync(dataset, Math.Clamp(limit, 1, 100), cancellationToken);

        return TypedResults.Ok(new { runs });
    }

    /// <summary>
    /// Runs a dataset and stores what happened.
    ///
    /// Accepted rather than awaited. A dozen cases is a dozen model calls, which on local hardware
    /// is minutes - so the caller gets a run id and polls it, exactly as they would a workflow.
    ///
    /// The dataset is loaded before the run row is created, so a misspelled name is a 404 rather
    /// than a run that exists only to fail.
    /// </summary>
    private static async Task<IResult> StartAsync(
        StartEvaluationRequest request,
        HttpContext context,
        EvalRunner runner,
        IServiceScopeFactory scopes,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden(
                    "evals.not_authorized",
                    "Starting an evaluation run requires admin.manage: it spends model capacity and "
                    + "records how this deployment behaves.")
                .ToProblem(context);
        }

        try
        {
            runner.LoadCases(request.Dataset);
        }
        catch (FileNotFoundException)
        {
            return Error.NotFound(
                    "evals.dataset_not_found",
                    $"There is no dataset called '{request.Dataset}'.")
                .ToProblem(context);
        }

        var cases = runner.LoadCases(request.Dataset);

        var runId = await runner.StartAsync(
            caller, request.Dataset, request.Subject ?? "chat", cancellationToken);

        // The work runs on its own scope, owned by this layer because it is the only one that can
        // assign the tenant - TenantProvider is in Infrastructure and the AI project must not
        // reference it. The same shape the background workflow runner already uses.
        //
        // Not awaited: a dozen cases is a dozen model calls, minutes on local hardware.
        _ = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();

            // Without this the capabilities the cases call would query with no tenant, and the
            // evaluation would measure retrieval across every tenant's data at once - which is both
            // wrong and the kind of wrong that looks like a better score.
            scope.ServiceProvider.GetRequiredService<TenantProvider>().Assign(caller.TenantId);

            using var ambient = AmbientTenant.Use(caller.TenantId);

            await scope.ServiceProvider
                .GetRequiredService<EvalRunner>()
                .ExecuteAsync(runId, caller, cases, request.Subject ?? "chat");
        }, CancellationToken.None);

        return TypedResults.Accepted($"/api/evals/{runId}", new { runId, request.Dataset });
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        HttpContext context,
        IEvaluationStore evaluations,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden("evals.not_authorized", "Reading evaluation runs requires admin.manage.")
                .ToProblem(context);
        }

        var run = await evaluations.GetAsync(id, cancellationToken);

        if (run is null)
        {
            return Error.NotFound("evals.not_found", "No such evaluation run.").ToProblem(context);
        }

        var results = await evaluations.ResultsAsync(id, cancellationToken);

        return TypedResults.Ok(new
        {
            run,
            results = results.Select(result => new
            {
                result.CaseId,
                result.ChecksPassed,
                result.ChecksTotal,
                result.Fraction,
                failures = Deserialise(result.Failures),

                // Reported beside the deterministic verdict, never folded into it. A judge that
                // could change pass or fail would be a gate that can be argued with.
                judgeScore = result.JudgeScore,
                result.DurationMs
            })
        });
    }

    /// <summary>
    /// What moved between two runs.
    ///
    /// Reports warnings rather than refusing when the two are not strictly comparable - different
    /// datasets, different subjects, or the same prompt hash on both sides. Comparing across a model
    /// change is sometimes exactly what somebody wants; doing it without noticing is the failure.
    /// </summary>
    private static async Task<IResult> CompareAsync(
        Guid a,
        Guid b,
        HttpContext context,
        IEvaluationStore evaluations,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden("evals.not_authorized", "Comparing evaluation runs requires admin.manage.")
                .ToProblem(context);
        }

        var before = await evaluations.GetAsync(a, cancellationToken);
        var after = await evaluations.GetAsync(b, cancellationToken);

        if (before is null || after is null)
        {
            return Error.NotFound(
                    "evals.not_found",
                    "One or both of those evaluation runs does not exist for this tenant.")
                .ToProblem(context);
        }

        var comparison = EvaluationComparer.Compare(
            before,
            await evaluations.ResultsAsync(a, cancellationToken),
            after,
            await evaluations.ResultsAsync(b, cancellationToken));

        return TypedResults.Ok(comparison);
    }

    private static object? Deserialise(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<JsonElement>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// What somebody thought of a run's answer.
///
/// The opposite direction from evaluation: an evaluation asks whether the platform met a standard
/// somebody wrote down in advance, and this is somebody saying the standard was wrong or missing.
///
/// Anyone who can see a run can rate it. Restricting feedback to administrators would collect it
/// from the people least likely to be surprised by an answer.
/// </summary>
public static class FeedbackEndpoints
{
    public static IEndpointRouteBuilder MapFeedbackEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/workflows/{id:guid}/feedback", SubmitAsync)
            .WithTags("Evaluation")
            .WithName("SubmitRunFeedback")
            .WithSummary("Records whether a run's answer was helpful.")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    private static async Task<IResult> SubmitAsync(
        Guid id,
        FeedbackRequest request,
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        // The tenant filter means a run belonging to somebody else is simply not found, so this
        // doubles as the authorization check.
        var exists = await db.WorkflowExecutions
            .AnyAsync(execution => execution.Id == id, cancellationToken);

        if (!exists)
        {
            return Error.NotFound("workflow.not_found", "No such workflow run.").ToProblem(context);
        }

        var existing = await db.RunFeedback
            .FirstOrDefaultAsync(
                feedback => feedback.WorkflowExecutionId == id && feedback.UserId == caller.UserId,
                cancellationToken);

        if (existing is null)
        {
            db.RunFeedback.Add(new RunFeedback
            {
                TenantId = caller.TenantId,
                WorkflowExecutionId = id,
                UserId = caller.UserId,
                Helpful = request.Helpful,
                Reason = Truncate(request.Reason)
            });
        }
        else
        {
            // Replaced rather than added. "I changed my mind" should not become two contradictory
            // opinions from the same person.
            existing.Helpful = request.Helpful;
            existing.Reason = Truncate(request.Reason);
            existing.UpdatedAt = DateTimeOffset.UtcNow;

            // Promotion is cleared: the feedback that was reviewed is no longer the feedback that
            // is there, so an administrator should look again before it counts as a golden case.
            existing.Promoted = false;
        }

        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.NoContent();
    }

    private static string? Truncate(string? reason) =>
        reason is null || reason.Length <= 2_000 ? reason : reason[..2_000];
}

/// <param name="Helpful">
/// Deliberately binary. A five-point scale invites a middle nobody can act on.
/// </param>
public sealed record FeedbackRequest(bool Helpful, string? Reason = null);

/// <param name="Subject">
/// What is being measured - an agent name, or "chat" for the plain assistant. Recorded with the
/// run so two results can be told apart later.
/// </param>
public sealed record StartEvaluationRequest(string Dataset, string? Subject = null);
