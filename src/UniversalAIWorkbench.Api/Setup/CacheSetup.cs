using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Setup;

internal static class CacheSetup
{
    /// <summary>Redis when ConnectionStrings:Redis is set, otherwise in-process memory.</summary>
    public static void AddWorkbenchCache(this WebApplicationBuilder builder)
    {
        // Redis backs idempotency so a replayed key is recognised across instances. Without a shared
        // store, a retry that lands on a different instance would execute a second time - exactly the
        // case idempotency exists to prevent.
        var redisConnection = ConnectionStrings.Redis(
            builder.Configuration.GetConnectionString("Redis") ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(redisConnection))
        {
            builder.Services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redisConnection;
                options.InstanceName = "workbench:";
            });
        }
        else
        {
            // In-memory keeps single-instance development working, and is explicitly not sufficient for
            // a scaled-out deployment.
            builder.Services.AddDistributedMemoryCache();
        }
    }
}
