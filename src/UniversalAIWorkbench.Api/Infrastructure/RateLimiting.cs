using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Request rate limiting.
///
/// Limits are tiered by what a request actually costs, not by endpoint tidiness. A health probe,
/// a chat completion and a multi-agent workflow differ by orders of magnitude in the work they
/// provoke, and one shared limit would be either useless for the cheap path or crippling for it.
///
/// The partition key is the authenticated tenant and user - never the client IP. IP is shared by
/// everyone behind a NAT or a corporate proxy, so an IP-keyed limit punishes colleagues for each
/// other's traffic while doing nothing about a single authenticated caller with many addresses.
/// It is also trivially varied by an attacker and trivially forged via a header.
/// </summary>
public static class RateLimiting
{
    public const string Api = "api";
    public const string Ai = "ai";
    public const string Workflows = "workflows";
    public const string Mcp = "mcp";

    public static IServiceCollection AddWorkbenchRateLimiting(
        this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(RateLimitOptions.SectionName).Get<RateLimitOptions>()
            ?? new RateLimitOptions();

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Tells the caller when to come back rather than leaving them to guess and hammer.
            limiter.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }

                context.HttpContext.Response.ContentType = "application/problem+json";

                await context.HttpContext.Response.WriteAsJsonAsync(new
                {
                    type = "https://tools.ietf.org/html/rfc9110#section-15.5.29",
                    title = "Too many requests",
                    status = StatusCodes.Status429TooManyRequests,
                    detail = "You have exceeded the request limit for this operation. Retry shortly.",
                    code = "rate_limit.exceeded",
                    correlationId = context.HttpContext.GetCorrelationId()
                }, cancellationToken);
            };

            // General API traffic. A sliding window rather than a fixed one, because a fixed window
            // lets a caller spend the whole budget at the boundary and the whole next budget
            // immediately after - twice the intended burst at the moment it matters least.
            limiter.AddPolicy(Api, context => RateLimitPartition.GetSlidingWindowLimiter(
                PartitionKey(context),
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = options.Api.PermitLimit,
                    Window = TimeSpan.FromSeconds(options.Api.WindowSeconds),
                    SegmentsPerWindow = 6,
                    QueueLimit = 0
                }));

            // AI calls: expensive, slow, and the thing worth protecting. Concurrency is what
            // actually matters for a model runtime - two simultaneous requests to a local model
            // make both slower rather than finishing either sooner - so this caps in-flight work
            // rather than arrivals.
            limiter.AddPolicy(Ai, context => RateLimitPartition.GetConcurrencyLimiter(
                PartitionKey(context),
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = options.Ai.ConcurrentRequests,
                    QueueLimit = options.Ai.QueueLimit,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                }));

            // Workflows are the most expensive thing the platform does. A token bucket allows a
            // small burst - a person legitimately kicks off a few investigations at once - while
            // holding the sustained rate low.
            limiter.AddPolicy(Workflows, context => RateLimitPartition.GetTokenBucketLimiter(
                PartitionKey(context),
                _ => new TokenBucketRateLimiterOptions
                {
                    TokenLimit = options.Workflows.Burst,
                    TokensPerPeriod = options.Workflows.TokensPerPeriod,
                    ReplenishmentPeriod = TimeSpan.FromSeconds(options.Workflows.ReplenishmentSeconds),
                    QueueLimit = 0,
                    AutoReplenishment = true
                }));

            limiter.AddPolicy(Mcp, context => RateLimitPartition.GetSlidingWindowLimiter(
                PartitionKey(context),
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = options.Mcp.PermitLimit,
                    Window = TimeSpan.FromSeconds(options.Mcp.WindowSeconds),
                    SegmentsPerWindow = 4,
                    QueueLimit = 0
                }));
        });

        return services;
    }

    /// <summary>
    /// Builds the partition key from the authenticated identity.
    ///
    /// Tenant is included as well as user so that one tenant cannot exhaust a shared pool, and so
    /// that per-tenant limits remain expressible later without re-keying everything.
    ///
    /// Falls back to the connection address only for genuinely anonymous endpoints. That is a
    /// deliberately weak last resort, not the primary scheme.
    /// </summary>
    private static string PartitionKey(HttpContext context)
    {
        var user = context.User;

        if (user.Identity?.IsAuthenticated == true)
        {
            var tenant = user.FindFirst(CallerContextResolver.TenantClaim)?.Value ?? "unknown";
            var subject = user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "unknown";

            return $"u:{tenant}:{subject}";
        }

        var environment = context.RequestServices.GetRequiredService<IHostEnvironment>();
        if (environment.IsDevelopment())
        {
            // Matches the development identity, so local testing exercises the same partitioning
            // shape as production rather than a different one.
            return "u:acme:dev-user";
        }

        return $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
    }
}
