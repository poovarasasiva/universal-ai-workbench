using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Setup;

internal static class DatabaseSetup
{
    public static async Task MigrateAndSeedInDevelopmentAsync(this WebApplication app)
    {
        // Migrations and seeding run in system context, outside any tenant. Doing this at startup is
        // appropriate for local development; production deploys apply migrations as a separate step so a
        // rolling deployment cannot have two versions racing to alter the same schema.
        if (app.Environment.IsDevelopment())
        {
            await using var scope = app.Services.CreateAsyncScope();
            var tenantProvider = scope.ServiceProvider.GetRequiredService<TenantProvider>();
            tenantProvider.AssignSystemContext();

            var db = scope.ServiceProvider.GetRequiredService<WorkbenchDbContext>();
            var startupLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");

            await db.Database.MigrateAsync();
            await SeedData.SeedAsync(db, startupLogger, CancellationToken.None);
        }
    }
}
