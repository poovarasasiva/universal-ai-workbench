using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Quotas;
using UniversalAIWorkbench.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// What today's work has used and cost.
///
/// Readable by any authenticated caller for their own tenant, because a budget nobody can see is a
/// budget that is discovered by being refused. The figures here are the same ones the quota guard
/// decides on, read from the same store - a dashboard computing its own version would eventually
/// disagree with the thing actually stopping the work, and the disagreement would be found during
/// an incident.
/// </summary>
public static class UsageEndpoints
{
    public static IEndpointRouteBuilder MapUsageEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/usage/today", TodayAsync)
            .WithTags("Usage")
            .WithName("GetUsageToday")
            .WithSummary("Tokens and spend so far today, against whatever limits apply.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    private static async Task<IResult> TodayAsync(
        HttpContext context,
        TokenQuotaGuard quotas,
        ITokenQuotaStore store,
        IOptionsMonitor<QuotaOptions> options,
        IOptionsMonitor<PricingOptions> pricing,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var tokens = await quotas.GetStateAsync(caller.TenantId, cancellationToken);

        var (tenantSpend, userSpend) = await store.GetSpendAsync(
            caller.TenantId,
            caller.UserId,
            DateOnly.FromDateTime(DateTime.UtcNow),
            cancellationToken);

        var limits = options.CurrentValue;

        return TypedResults.Ok(new
        {
            // The currency is reported rather than assumed by the client: no conversion happens
            // anywhere, so a client that guessed would eventually label one currency as another.
            currency = pricing.CurrentValue.Currency,

            tokens = new
            {
                used = tokens.Used,
                limit = tokens.Limit,
                remaining = tokens.Remaining
            },

            spend = new
            {
                tenant = tenantSpend,
                user = userSpend,

                // Null limits mean unlimited, not zero. A screen that rendered "0 of 0" for an
                // unconfigured budget would read as "you have nothing left".
                tenantLimit = limits.DailyCostPerTenant > 0 ? limits.DailyCostPerTenant : (decimal?)null,
                userLimit = limits.DailyCostPerUser > 0 ? limits.DailyCostPerUser : (decimal?)null
            },

            // Said plainly, because zero spend on a local deployment is the normal case and looks
            // like a broken meter otherwise.
            priced = pricing.CurrentValue.Models.Count > 0,

            correlationId = caller.CorrelationId
        });
    }
}
