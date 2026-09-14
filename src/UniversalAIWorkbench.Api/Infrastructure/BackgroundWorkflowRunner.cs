using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Quotas;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Infrastructure;

public interface IBackgroundWorkflowRunner
{
    /// <summary>
    /// Wakes the workers. The run itself is already durable - it is a row - so this only shortens
    /// the delay before somebody picks it up.
    /// </summary>
    void Notify();

    bool TryCancel(Guid executionId);
}

/// <summary>
/// Runs workflows off the request thread, taking them from the database rather than from memory.
///
/// There was an in-memory channel here. Everything in it was lost on process exit: a deploy turned
/// in-flight runs into Abandoned rows up to timeout + five minutes later, and a run that had been
/// accepted but not started simply never happened. The row was always the durable record; the
/// queue just did not use it.
///
/// Now the table is the queue. A worker claims a row with a lease, renews that lease while it
/// works, and releases it on a clean shutdown so the next instance does not wait the lease out. A
/// worker that dies loses its lease and the run is picked up again.
///
/// Concurrency is still capped. Each run holds a model conversation, and a local runtime serving
/// several at once slows all of them rather than completing any.
/// </summary>
public sealed class BackgroundWorkflowRunner : BackgroundService, IBackgroundWorkflowRunner
{
    /// <summary>
    /// How long a claim survives without a heartbeat. Comfortably longer than the heartbeat
    /// interval, so an ordinary pause - a slow model call, a garbage collection - does not look
    /// like a dead worker.
    /// </summary>
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long to wait before looking again when there was nothing to do. Short enough that a run
    /// enqueued by another instance starts promptly, long enough not to poll a database pointlessly
    /// while idle. Notify() short-circuits it for work this instance accepted.
    /// </summary>
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _running = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BackgroundWorkflowRunner> _logger;
    private readonly int _maxConcurrency;
    private readonly int _maxAttempts;

    /// <summary>
    /// Identifies this process among any others sharing the database. Distinct per start, so a
    /// restarted instance does not inherit claims made by the process it replaced - those should
    /// lapse and be picked up cleanly rather than look like they are still being worked on.
    /// </summary>
    private readonly string _workerId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.CreateVersion7()}";

    public BackgroundWorkflowRunner(
        IServiceScopeFactory scopeFactory,
        ILogger<BackgroundWorkflowRunner> logger,
        IOptions<WorkflowOptions> options)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _maxConcurrency = options.Value.MaxParallelOperations;
        _maxAttempts = options.Value.MaxAttempts;
    }

    public void Notify()
    {
        // Release once per notification, capped by the worker count: more permits than workers
        // would just make the next few claim attempts find nothing.
        if (_wake.CurrentCount < _maxConcurrency)
        {
            _wake.Release();
        }
    }

    public bool TryCancel(Guid executionId)
    {
        if (!_running.TryGetValue(executionId, out var source))
        {
            return false;
        }

        source.Cancel();
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Workflow runner {WorkerId} starting with {Workers} worker(s).", _workerId, _maxConcurrency);

        var workers = Enumerable
            .Range(0, _maxConcurrency)
            .Select(_ => Task.Run(() => WorkerLoopAsync(stoppingToken), CancellationToken.None));

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private async Task WorkerLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            ClaimedRun? run = null;

            try
            {
                run = await ClaimAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A worker must never die: losing one would silently reduce throughput for the
                // lifetime of the process.
                _logger.LogError(ex, "Claiming a workflow run failed.");
            }

            if (run is null)
            {
                // Wait for a notification or the idle interval, whichever comes first.
                try
                {
                    await _wake.WaitAsync(IdleDelay, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            await ExecuteClaimedAsync(run, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task<ClaimedRun?> ClaimAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();

        // Claiming crosses tenants by nature: a worker does not know whose run is next until it
        // has one. Crossing the boundary is an explicit act rather than an accidental absence.
        scope.ServiceProvider.GetRequiredService<TenantProvider>().AssignSystemContext();

        return await scope.ServiceProvider
            .GetRequiredService<IWorkflowQueue>()
            .ClaimNextAsync(_workerId, Lease, _maxAttempts, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task ExecuteClaimedAsync(ClaimedRun run, CancellationToken stoppingToken)
    {
        using var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        _running[run.ExecutionId] = jobCancellation;

        using var heartbeat = new CancellationTokenSource();
        var beating = HeartbeatAsync(run.ExecutionId, jobCancellation, heartbeat.Token);

        try
        {
            await RunAsync(run, jobCancellation.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex, "Workflow run {ExecutionId} failed in the background runner.", run.ExecutionId);
        }
        finally
        {
            _running.TryRemove(run.ExecutionId, out _);

            await heartbeat.CancelAsync().ConfigureAwait(false);
            await beating.ConfigureAwait(false);

            if (stoppingToken.IsCancellationRequested)
            {
                // Shutting down mid-run. Hand the run back so another instance - or this one after
                // a restart - takes it immediately rather than waiting the lease out.
                await ReleaseAsync(run.ExecutionId).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Keeps the claim alive, and stops the run if it is ever lost.
    ///
    /// Losing a lease means something else now owns this run. Continuing would put two workers on
    /// the same workflow, which is the exact failure the lease exists to prevent - so the run is
    /// cancelled rather than allowed to finish alongside its replacement.
    /// </summary>
    private async Task HeartbeatAsync(
        Guid executionId, CancellationTokenSource runCancellation, CancellationToken stopBeating)
    {
        while (!stopBeating.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Heartbeat, stopBeating).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<TenantProvider>().AssignSystemContext();

                var held = await scope.ServiceProvider
                    .GetRequiredService<IWorkflowQueue>()
                    .RenewAsync(executionId, _workerId, Lease, CancellationToken.None)
                    .ConfigureAwait(false);

                if (!held)
                {
                    _logger.LogWarning(
                        "Lost the lease on run {ExecutionId}; stopping it here.", executionId);

                    await runCancellation.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
            catch (Exception ex)
            {
                // A failed heartbeat is not fatal on its own - the lease outlives several - so the
                // run continues and the next beat decides.
                _logger.LogWarning(ex, "Heartbeat failed for run {ExecutionId}.", executionId);
            }
        }
    }

    private async Task ReleaseAsync(Guid executionId)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantProvider>().AssignSystemContext();

            await scope.ServiceProvider
                .GetRequiredService<IWorkflowQueue>()
                .ReleaseAsync(executionId, _workerId, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Not fatal: the lease will lapse and the run will be reclaimed anyway. This only
            // makes it happen sooner.
            _logger.LogWarning(ex, "Could not release run {ExecutionId} on shutdown.", executionId);
        }
    }

    private async Task RunAsync(ClaimedRun run, CancellationToken cancellationToken)
    {
        // A fresh scope per run: the engine, its stores and its tools are all scoped services, and
        // sharing a scope between concurrent runs would share a DbContext across threads.
        await using var scope = _scopeFactory.CreateAsyncScope();

        var tenantProvider = scope.ServiceProvider.GetRequiredService<TenantProvider>();
        tenantProvider.Assign(run.Caller.TenantId);

        // The model pipeline is a singleton and cannot be given a scoped tenant, so the tenant to
        // meter against travels with the asynchronous flow instead. Set here rather than inside
        // the engine because this is where a run begins: every model call the workflow makes,
        // however many agents deep, happens inside this scope.
        using var ambient = AmbientTenant.Use(run.Caller.TenantId);

        var engine = scope.ServiceProvider.GetRequiredService<WorkflowEngine>();

        var result = await engine
            .RunAsync(run.WorkflowName, run.Input, run.Caller, run.ExecutionId, cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            _logger.LogWarning(
                "Workflow {Workflow} run {ExecutionId} ended with {Code} on attempt {Attempt}.",
                run.WorkflowName, run.ExecutionId, result.Error!.Code, run.Attempts);
        }
    }

    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }
}
