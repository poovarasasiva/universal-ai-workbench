using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

public sealed record CreateScheduleRequest
{
    [Required, StringLength(128, MinimumLength = 1)]
    public required string Name { get; init; }

    /// <summary>Five or six field cron, evaluated in UTC.</summary>
    [Required, StringLength(128, MinimumLength = 1)]
    public required string Cron { get; init; }

    /// <summary>"workflow" or "agent".</summary>
    [Required, StringLength(16)]
    public string Kind { get; init; } = "workflow";

    [Required, StringLength(128, MinimumLength = 1)]
    public required string Target { get; init; }

    [Required, StringLength(4_000, MinimumLength = 1)]
    public required string Input { get; init; }

    /// <summary>
    /// The roles the scheduled run executes with.
    ///
    /// Stated rather than inherited from whoever creates the schedule, because an unattended job
    /// should not quietly hold its author's access - which changes, and which nobody re-reviews on
    /// the job's behalf.
    /// </summary>
    [MaxLength(8)]
    public IReadOnlyList<string> RunAsRoles { get; init; } = [];
}

/// <summary>
/// Schedules: work the platform starts on its own.
///
/// Creating one needs admin.manage, and that is the whole of the authorization argument. A schedule
/// names the roles its runs execute with, so anyone who could create one could grant themselves any
/// access the platform has, on a timer, without anybody approving it. That is administration, not
/// ordinary use.
///
/// The roles are checked against what the creator holds anyway - see CreateAsync. An administrator
/// may already grant themselves anything, but making the escalation explicit means the audit entry
/// shows what they gave the job rather than a name that has to be looked up elsewhere.
/// </summary>
public static class ScheduleEndpoints
{
    public static IEndpointRouteBuilder MapScheduleEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/schedules")
            .WithTags("Schedules")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapGet("/", ListAsync)
            .WithName("ListSchedules")
            .WithSummary("Every schedule for this tenant, with when it last fired and is next due.");

        group.MapPost("/", CreateAsync)
            .WithName("CreateSchedule")
            .WithSummary("Creates a schedule. Its runs execute as a service identity with stated roles.");

        group.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("DeleteSchedule")
            .WithSummary("Removes a schedule. Runs it already started are unaffected.");

        return routes;
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden("schedule.not_authorized", "You may not read schedules.")
                .ToProblem(context);
        }

        var schedules = await db.Schedules
            .AsNoTracking()
            .OrderBy(schedule => schedule.Name)
            .Select(schedule => new
            {
                schedule.Id,
                schedule.Name,
                schedule.Cron,
                kind = schedule.Kind.ToString(),
                schedule.Target,
                schedule.Enabled,
                schedule.RunAsUser,
                runAsRoles = schedule.RunAsRoles,
                schedule.LastFiredAt,
                schedule.NextDueAt
            })
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new { schedules, correlationId = caller.CorrelationId });
    }

    private static async Task<IResult> CreateAsync(
        [FromBody] CreateScheduleRequest request,
        HttpContext context,
        WorkbenchDbContext db,
        WorkflowRegistry workflows,
        IAuditSink audit,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden("schedule.not_authorized", "You may not create schedules.")
                .ToProblem(context);
        }

        if (!Enum.TryParse<ScheduleKind>(request.Kind, ignoreCase: true, out var kind))
        {
            return Error.Validation(
                    "schedule.unknown_kind", "Kind must be 'workflow' or 'agent'.")
                .ToProblem(context);
        }

        // A workflow that does not exist would produce a run that fails every time it fires, on a
        // timer, for ever. Checked here rather than discovered at 3am.
        if (kind == ScheduleKind.Workflow && !workflows.Definitions.Any(
                definition => string.Equals(definition.Name, request.Target, StringComparison.OrdinalIgnoreCase)))
        {
            return Error.Validation(
                    "schedule.unknown_workflow", $"No workflow named '{request.Target}'.")
                .ToProblem(context);
        }

        var roles = request.RunAsRoles
            .Select(role => role.Trim())
            .Where(role => role.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (roles.Count == 0)
        {
            return Error.Validation(
                    "schedule.no_roles",
                    "A schedule must state the roles its runs execute with. A run with no roles can "
                    + "do nothing, which is a schedule that fails silently every time it fires.")
                .ToProblem(context);
        }

        // A creator cannot give a job more than they hold themselves. Administrators can already
        // grant themselves anything, so this is not a barrier - it is a record, and it stops an
        // administrator from accidentally creating a job that outranks them.
        var beyond = roles.Where(role => !caller.Roles.Contains(role, StringComparer.OrdinalIgnoreCase)).ToList();

        if (beyond.Count > 0)
        {
            return Error.Forbidden(
                    "schedule.roles_exceed_creator",
                    $"You cannot give a schedule roles you do not hold yourself: {string.Join(", ", beyond)}.")
                .ToProblem(context);
        }

        var schedule = new Schedule
        {
            TenantId = caller.TenantId,
            Name = request.Name.Trim(),
            Cron = request.Cron.Trim(),
            Kind = kind,
            Target = request.Target.Trim(),
            Input = request.Input,

            // A service identity derived from the schedule, not the creator's account. See the
            // entity for why.
            RunAsUser = $"schedule:{request.Name.Trim()}",
            RunAsRoles = string.Join(',', roles),
            CreatedBy = caller.UserId
        };

        schedule.NextDueAt = ScheduleService.NextOccurrence(schedule, DateTimeOffset.UtcNow);

        if (schedule.NextDueAt is null)
        {
            return Error.Validation(
                    "schedule.invalid_cron",
                    $"'{request.Cron}' is not a cron expression that will ever fire.")
                .ToProblem(context);
        }

        db.Schedules.Add(schedule);
        await db.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(new AuditEntry
        {
            CorrelationId = caller.CorrelationId,
            TenantId = caller.TenantId,
            UserId = caller.UserId,
            Action = "schedule.created",
            Resource = schedule.Id.ToString(),
            Tool = schedule.Target,
            Risk = RiskLevel.HighRiskWrite,
            Result = "succeeded",
            ReasonCode = $"as:{string.Join('|', roles)}",
            TimestampUtc = DateTimeOffset.UtcNow
        }, cancellationToken);

        return TypedResults.Created($"/api/schedules/{schedule.Id}", new
        {
            schedule.Id,
            schedule.Name,
            schedule.NextDueAt,
            runAsRoles = roles,
            correlationId = caller.CorrelationId
        });
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        HttpContext context,
        WorkbenchDbContext db,
        IAuditSink audit,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.AdminManage))
        {
            return Error.Forbidden("schedule.not_authorized", "You may not remove schedules.")
                .ToProblem(context);
        }

        var schedule = await db.Schedules.FirstOrDefaultAsync(
            record => record.Id == id, cancellationToken);

        if (schedule is null)
        {
            return Error.NotFound("schedule.not_found", "No such schedule.").ToProblem(context);
        }

        db.Schedules.Remove(schedule);
        await db.SaveChangesAsync(cancellationToken);

        await audit.WriteAsync(new AuditEntry
        {
            CorrelationId = caller.CorrelationId,
            TenantId = caller.TenantId,
            UserId = caller.UserId,
            Action = "schedule.deleted",
            Resource = id.ToString(),
            Tool = schedule.Target,
            Risk = RiskLevel.HighRiskWrite,
            Result = "succeeded",
            TimestampUtc = DateTimeOffset.UtcNow
        }, cancellationToken);

        return TypedResults.NoContent();
    }
}
