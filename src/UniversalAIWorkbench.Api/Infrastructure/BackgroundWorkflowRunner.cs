using System.Collections.Concurrent;
using System.Threading.Channels;
using UniversalAIWorkbench.Application.Quotas;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Infrastructure;

public interface IBackgroundWorkflowRunner
{
    void Enqueue(string workflowName, string input, CallerContext caller, Guid executionId);

    bool TryCancel(Guid executionId);
}

/// <param name="Caller">
/// Captured at enqueue time from the authenticated request. The run executes later with exactly
/// these permissions - it never re-derives or elevates them.
/// </param>
internal sealed record WorkflowJob(
    string WorkflowName, string Input, CallerContext Caller, Guid ExecutionId);

/// <summary>
/// Runs workflows off the request thread.
///
/// A bounded channel rather than an unbounded queue: work arrives faster than a local model can
/// consume it, and an unbounded queue would absorb that silently until memory ran out. Full means
/// the caller is told the system is saturated, which is the honest answer.
///
/// Concurrency is capped for the same reason. Each run holds a model conversation, and a local
/// runtime serving several at once slows all of them rather than completing any.
/// </summary>
public sealed class BackgroundWorkflowRunner : BackgroundService, IBackgroundWorkflowRunner
{
    private readonly Channel<WorkflowJob> _queue;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _running = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BackgroundWorkflowRunner> _logger;
    private readonly int _maxConcurrency;

    public BackgroundWorkflowRunner(
        IServiceScopeFactory scopeFactory,
        ILogger<BackgroundWorkflowRunner> logger,
        Microsoft.Extensions.Options.IOptions<Application.Configuration.WorkflowOptions> options)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _maxConcurrency = options.Value.MaxParallelOperations;

        // FullMode governs WriteAsync, which this class never calls - Enqueue uses TryWrite and
        // fails fast instead. That is deliberate: Enqueue runs on the request thread, and blocking
        // an HTTP request until a local model frees a worker would turn saturation into a pile of
        // hung connections. Refusing is the honest answer. The mode is set anyway so that a future
        // WriteAsync caller inherits back-pressure rather than silent dropping.
        _queue = Channel.CreateBounded<WorkflowJob>(new BoundedChannelOptions(capacity: 100)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });
    }

    public void Enqueue(string workflowName, string input, CallerContext caller, Guid executionId)
    {
        var job = new WorkflowJob(workflowName, input, caller, executionId);

        if (!_queue.Writer.TryWrite(job))
        {
            _logger.LogWarning(
                "Workflow queue is full; run {ExecutionId} was not accepted.", executionId);

            throw new InvalidOperationException("The workflow queue is full. Try again shortly.");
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
        var workers = Enumerable
            .Range(0, _maxConcurrency)
            .Select(_ => Task.Run(() => WorkerLoopAsync(stoppingToken), stoppingToken));

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private async Task WorkerLoopAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            // Linked so both shutdown and an explicit cancel request stop the run.
            using var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _running[job.ExecutionId] = jobCancellation;

            try
            {
                await RunAsync(job, jobCancellation.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A worker must never die: losing it would silently reduce throughput for the
                // lifetime of the process.
                _logger.LogError(ex, "Workflow run {ExecutionId} failed in the background runner.",
                    job.ExecutionId);
            }
            finally
            {
                _running.TryRemove(job.ExecutionId, out _);
            }
        }
    }

    private async Task RunAsync(WorkflowJob job, CancellationToken cancellationToken)
    {
        // A fresh scope per run: the engine, its stores and its tools are all scoped services, and
        // sharing a scope between concurrent runs would share a DbContext across threads.
        await using var scope = _scopeFactory.CreateAsyncScope();

        var tenantProvider = scope.ServiceProvider.GetRequiredService<TenantProvider>();
        tenantProvider.Assign(job.Caller.TenantId);

        // The model pipeline is a singleton and cannot be given a scoped tenant, so the tenant to
        // meter against travels with the asynchronous flow instead. Set here rather than inside
        // the engine because this is where a run begins: every model call the workflow makes,
        // however many agents deep, happens inside this scope.
        using var ambient = AmbientTenant.Use(job.Caller.TenantId);

        var engine = scope.ServiceProvider.GetRequiredService<WorkflowEngine>();

        var result = await engine
            .RunAsync(job.WorkflowName, job.Input, job.Caller, job.ExecutionId, cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            _logger.LogWarning(
                "Workflow {Workflow} run {ExecutionId} ended with {Code}.",
                job.WorkflowName, job.ExecutionId, result.Error!.Code);
        }
    }
}
