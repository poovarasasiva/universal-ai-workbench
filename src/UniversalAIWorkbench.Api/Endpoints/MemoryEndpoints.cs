using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Memory;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// What the platform remembers about you, and how to make it stop.
///
/// This exists because memory without inspection is a system quietly accumulating claims about
/// somebody with no way for them to disagree. A person can see everything it holds about them and
/// delete any of it - through the API, not by asking an administrator.
///
/// Every route is scoped to the caller by the store, not by a parameter. There is no "whose
/// memories" argument to get wrong, and no route that takes a user id.
/// </summary>
public static class MemoryEndpoints
{
    public static IEndpointRouteBuilder MapMemoryEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/memories")
            .WithTags("Memory")
            .RequireAuthorization();

        group.MapGet("/", ListAsync)
            .WithName("ListMemories")
            .WithSummary("Everything the platform remembers about you.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapDelete("/{id:guid}", ForgetAsync)
            .WithName("ForgetMemory")
            .WithSummary("Removes one remembered thing.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapDelete("/", ForgetAllAsync)
            .WithName("ForgetAllMemories")
            .WithSummary("Removes everything the platform remembers about you.")
            .RequireRateLimiting(RateLimiting.Api);

        return group;
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        IMemoryStore memories,
        IOptionsMonitor<MemoryOptions> options,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var settings = options.CurrentValue;

        var items = await memories.ListAsync(caller, settings.MaxPerUser, cancellationToken);

        return TypedResults.Ok(new
        {
            // Reported even when empty, because "memory is off" and "we remember nothing about
            // you" are different answers and a person asking deserves the right one.
            enabled = settings.Enabled,

            count = items.Count,
            limit = settings.MaxPerUser,

            memories = items.Select(item => new
            {
                item.Id,
                item.Content,
                scope = item.Scope.ToString(),
                kind = item.Kind.ToString(),
                item.CreatedAt,

                // When it stops being recalled. Shown because a memory that expires is a different
                // promise from one that does not.
                item.ExpiresAt
            })
        });
    }

    private static async Task<IResult> ForgetAsync(
        Guid id,
        HttpContext context,
        IMemoryStore memories,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var removed = await memories.ForgetAsync(caller, id, cancellationToken);

        // 404 either way - whether it never existed or belongs to somebody else. A caller must not
        // be able to learn that a memory exists by the shape of the error they get for deleting it.
        return removed
            ? TypedResults.NoContent()
            : Error.NotFound("memory.not_found", "There is no such memory of yours.").ToProblem(context);
    }

    private static async Task<IResult> ForgetAllAsync(
        HttpContext context,
        IMemoryStore memories,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var removed = await memories.ForgetAllAsync(caller, cancellationToken);

        return TypedResults.Ok(new { removed });
    }
}
