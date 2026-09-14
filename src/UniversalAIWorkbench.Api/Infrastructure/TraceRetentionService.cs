using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Deletes expired trace rows.
///
/// A retention policy nothing enforces is a promise, not a policy. Traces hold arguments and
/// results - the data the audit trail deliberately refuses to keep - so the thing that makes
/// storing them acceptable is that they actually go away.
///
/// Runs in system context, across every tenant, because expiry is not a tenant's decision and a
/// per-tenant sweep would leave rows behind for any tenant that happened to be idle.
/// </summary>
public sealed class TraceRetentionService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<TraceOptions> _options;
    private readonly ILogger<TraceRetentionService> _logger;

    public TraceRetentionService(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<TraceOptions> options,
        ILogger<TraceRetentionService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Sweeps even when tracing is off, so that switching it off actually clears what was
        // already collected rather than leaving it until someone switches it back on.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Trace retention sweep failed; it will run again.");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();

        var tenantProvider = scope.ServiceProvider.GetRequiredService<TenantProvider>();

        // Expiry crosses tenants by nature. Crossing the boundary is an explicit act here rather
        // than an accidental absence of one.
        tenantProvider.AssignSystemContext();

        var factory = scope.ServiceProvider
            .GetRequiredService<IDbContextFactory<WorkbenchDbContext>>();

        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;

        var deleted = await db.ExecutionTraces
            .IgnoreQueryFilters()
            .Where(trace => trace.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        if (deleted > 0)
        {
            _logger.LogInformation("Removed {Count} expired trace entries.", deleted);
        }
    }
}
