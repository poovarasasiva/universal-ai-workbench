using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Workflows;

/// <summary>Registry of available workflows. Fixed at startup, like the capability registry.</summary>
public sealed class WorkflowRegistry
{
    private readonly IReadOnlyDictionary<string, IWorkflow> _workflows;

    public WorkflowRegistry(IEnumerable<IWorkflow> workflows)
    {
        var map = new Dictionary<string, IWorkflow>(StringComparer.OrdinalIgnoreCase);

        foreach (var workflow in workflows)
        {
            if (!map.TryAdd(workflow.Definition.Name, workflow))
            {
                throw new InvalidOperationException(
                    $"Duplicate workflow name '{workflow.Definition.Name}'.");
            }
        }

        _workflows = map;
    }

    public IReadOnlyCollection<WorkflowDefinition> Definitions =>
        _workflows.Values.Select(workflow => workflow.Definition).ToList();

    public Result<IWorkflow> Resolve(string name) =>
        _workflows.TryGetValue(name, out var workflow)
            ? Result<IWorkflow>.Success(workflow)
            : Error.NotFound("workflow.unknown", $"No workflow named '{name}' is registered.");
}

/// <summary>
/// Runs a workflow under enforced limits.
///
/// The engine knows nothing about any particular workflow. It authorizes the caller, builds the
/// bounded tool set, applies the timeout, persists progress, and records the outcome. Everything
/// that must not be skippable lives here rather than in the workflows, because a limit that each
/// workflow has to remember to apply is a limit that will eventually be missed.
/// </summary>
public sealed class WorkflowEngine
{
    private readonly WorkflowRegistry _registry;
    private readonly CapabilityToolProvider _toolProvider;
    private readonly IWorkflowStateStore _stateStore;
    private readonly IOptionsMonitor<WorkflowOptions> _options;
    private readonly ILogger<WorkflowEngine> _logger;

    public WorkflowEngine(
        WorkflowRegistry registry,
        CapabilityToolProvider toolProvider,
        IWorkflowStateStore stateStore,
        IOptionsMonitor<WorkflowOptions> options,
        ILogger<WorkflowEngine> logger)
    {
        _registry = registry;
        _toolProvider = toolProvider;
        _stateStore = stateStore;
        _options = options;
        _logger = logger;
    }

    public async Task<Result<WorkflowResult>> RunAsync(
        string workflowName,
        string input,
        CallerContext caller,
        Guid executionId,
        CancellationToken cancellationToken)
    {
        var resolved = _registry.Resolve(workflowName);
        if (!resolved.IsSuccess)
        {
            return Result<WorkflowResult>.Failure(resolved.Error!);
        }

        var workflow = resolved.Value;
        var definition = workflow.Definition;

        if (!caller.Has(definition.RequiredPermission))
        {
            return Error.Forbidden(
                "workflow.not_authorized",
                $"You do not have permission to run the '{definition.Name}' workflow.");
        }

        var limits = Resolve(definition.Limits, _options.CurrentValue);

        // Linked so a cancelled request stops the run, and the workflow timeout applies even if
        // the caller never cancels. Without the second, a stuck agent loop runs until the process
        // restarts.
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(limits.Timeout);

        var context = new WorkflowContext(
            _toolProvider.CreateFor(caller, definition, executionId, limits.MaxToolCalls),
            _stateStore,
            executionId,
            limits.MaxSteps,
            limits.MaxToolCalls,
            _logger);

        var stopwatch = Stopwatch.StartNew();

        await _stateStore
            .MarkRunningAsync(executionId, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var request = new WorkflowRequest
            {
                Input = input,
                Caller = caller,
                ExecutionId = executionId
            };

            var result = await workflow
                .ExecuteAsync(request, context, timeoutSource.Token)
                .ConfigureAwait(false);

            stopwatch.Stop();

            if (!result.IsSuccess)
            {
                await _stateStore
                    .MarkFailedAsync(executionId, result.Error!.Message, cancellationToken)
                    .ConfigureAwait(false);

                return result;
            }

            if (result.Value.ApprovalRequired)
            {
                // Suspended, not finished. The state is durable so the run can be resumed by a
                // different process after a human decides - approvals routinely outlive a request.
                await _stateStore
                    .MarkWaitingForApprovalAsync(executionId, cancellationToken)
                    .ConfigureAwait(false);

                _logger.LogInformation(
                    "Workflow {Workflow} suspended for approval after {Elapsed}ms.",
                    definition.Name, stopwatch.ElapsedMilliseconds);

                return result;
            }

            await _stateStore
                .MarkCompletedAsync(
                    executionId,
                    result.Value.Answer,
                    context.StepCount,
                    context.ToolCallCount,
                    cancellationToken)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "Workflow {Workflow} completed in {Elapsed}ms using {Steps} step(s).",
                definition.Name, stopwatch.ElapsedMilliseconds, context.StepCount);

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller cancelled. Recorded as cancelled, not failed - the distinction matters
            // when reading run history.
            await _stateStore.MarkCancelledAsync(executionId, CancellationToken.None).ConfigureAwait(false);
            return Error.Timeout("workflow.cancelled", "The workflow was cancelled.");
        }
        catch (OperationCanceledException)
        {
            await _stateStore
                .MarkFailedAsync(
                    executionId,
                    "The workflow exceeded its time limit.",
                    CancellationToken.None,
                    WorkflowStopReason.Timeout)
                .ConfigureAwait(false);

            _logger.LogWarning(
                "Workflow {Workflow} exceeded its {Timeout}s limit.",
                definition.Name, limits.Timeout.TotalSeconds);

            return Error.Timeout(
                "workflow.timeout",
                $"The workflow did not finish within {limits.Timeout.TotalSeconds:N0} seconds.");
        }
        catch (Quotas.TokenQuotaExceededException ex)
        {
            // Caught before the general handler so the reason survives. Being out of budget is an
            // expected outcome with an obvious remedy, and reporting it as "the workflow failed"
            // sends someone looking for a bug that is not there.
            _logger.LogWarning(
                "Workflow {Workflow} stopped: {Reason}", definition.Name, ex.Message);

            await _stateStore
                .MarkFailedAsync(executionId, ex.Message, CancellationToken.None)
                .ConfigureAwait(false);

            return Error.RateLimited("quota.tokens_exhausted", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Workflow {Workflow} failed unexpectedly.", definition.Name);

            await _stateStore
                .MarkFailedAsync(executionId, "The workflow failed.", CancellationToken.None)
                .ConfigureAwait(false);

            return Error.Workflow("workflow.failed", "The workflow could not be completed.");
        }
    }

    /// <summary>
    /// Combines configured defaults with any per-workflow override, taking the tighter of the two.
    /// A workflow may restrict itself further but may never raise its own ceiling, so the
    /// deployment-wide limit is a genuine bound.
    /// </summary>
    private static ResolvedLimits Resolve(WorkflowLimits? declared, WorkflowOptions configured) => new(
        MaxSteps: Math.Min(declared?.MaxSteps ?? configured.MaxSteps, configured.MaxSteps),
        MaxToolCalls: Math.Min(declared?.MaxToolCalls ?? configured.MaxToolCalls, configured.MaxToolCalls),
        MaxAgentTurns: Math.Min(declared?.MaxAgentTurns ?? configured.MaxAgentTurns, configured.MaxAgentTurns),
        Timeout: declared?.Timeout is { } declaredTimeout &&
                 declaredTimeout < TimeSpan.FromSeconds(configured.TimeoutSeconds)
            ? declaredTimeout
            : TimeSpan.FromSeconds(configured.TimeoutSeconds));

    private sealed record ResolvedLimits(
        int MaxSteps, int MaxToolCalls, int MaxAgentTurns, TimeSpan Timeout);
}
