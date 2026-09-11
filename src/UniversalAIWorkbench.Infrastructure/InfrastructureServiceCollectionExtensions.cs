using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Capabilities.Business;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddWorkbenchInfrastructure(
        this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres must be configured.");

        // Scoped provider: one tenant per request, assigned from the authenticated identity.
        services.AddScoped<TenantProvider>();
        services.AddScoped<ITenantProvider>(sp => sp.GetRequiredService<TenantProvider>());

        services.AddDbContext<WorkbenchDbContext>(options => options
            .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(
                maxRetryCount: 3,
                maxRetryDelay: TimeSpan.FromSeconds(5),
                errorCodesToAdd: null)));

        // Factory for work that must outlive or escape the request unit of work - notably audit
        // writes, which have to survive a rolled-back transaction.
        services.AddDbContextFactory<WorkbenchDbContext>(options => options
            .UseNpgsql(connectionString), lifetime: ServiceLifetime.Scoped);

        services.AddScoped<IOrderReadStore, OrderReadStore>();
        services.AddScoped<ICustomerReadStore, CustomerReadStore>();
        services.AddScoped<IAuditSink, DatabaseAuditSink>();

        services.AddScoped<ICapability, GetOrderStatus>();
        services.AddScoped<ICapability, GetCustomerOrders>();
        services.AddScoped<ICapability, GetCustomer>();
        services.AddScoped<ICapability, SearchCustomers>();

        services.AddScoped<CapabilityRegistry>();
        services.AddScoped<CapabilityAuthorizer>();
        services.AddScoped<CapabilityInvoker>();

        return services;
    }
}
