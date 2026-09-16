using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities;

/// <param name="Approval">
/// Set when the capability needs human approval. The effect has NOT happened; the caller is
/// expected to suspend the workflow and wait.
/// </param>
public sealed record CapabilityInvocation(
    CapabilityOutput? Output,
    ApprovalRequest? Approval,
    long DurationMs,
    bool Truncated)
{
    public bool RequiresApproval => Approval is not null;
}

/// <param name="Rationale">
/// The stated reason for the action, shown to the approving human. It comes from the model and is
/// therefore displayed as an unverified claim, never as a justification the platform vouches for.
/// </param>
public sealed record ApprovalRequest(
    Guid ApprovalId,
    string CapabilityName,
    string Rationale,
    JsonElement Arguments,
    RiskLevel Risk,
    string ExpectedEffect);

/// <summary>
/// The single path through which any capability runs. Nothing - not a workflow, not an agent, not
/// the MCP server - may call a capability handler directly, because this is where authorization,
/// timeouts, result bounding and auditing are applied.
/// </summary>
public sealed class CapabilityInvoker
{
    private readonly CapabilityRegistry _registry;
    private readonly CapabilityAuthorizer _authorizer;
    private readonly IApprovalGate _approvalGate;
    private readonly IAuditSink _audit;
    private readonly Tracing.IExecutionTraceSink _trace;
    private readonly ICapabilityIdempotencyStore _idempotency;
    private readonly IOptionsMonitor<WorkflowOptions> _limits;
    private readonly CapabilityPolicyEvaluator _policy;
    private readonly Activity.ActivityRecorder _activity;
    private readonly ILogger<CapabilityInvoker> _logger;

    public CapabilityInvoker(
        CapabilityRegistry registry,
        CapabilityAuthorizer authorizer,
        IApprovalGate approvalGate,
        IAuditSink audit,
        Tracing.IExecutionTraceSink trace,
        ICapabilityIdempotencyStore idempotency,
        IOptionsMonitor<WorkflowOptions> limits,
        CapabilityPolicyEvaluator policy,
        Activity.ActivityRecorder activity,
        ILogger<CapabilityInvoker> logger)
    {
        _registry = registry;
        _authorizer = authorizer;
        _approvalGate = approvalGate;
        _audit = audit;
        _trace = trace;
        _idempotency = idempotency;
        _limits = limits;
        _policy = policy;
        _activity = activity;
        _logger = logger;
    }

    public async Task<Result<CapabilityInvocation>> InvokeAsync(
        string capabilityName,
        JsonElement arguments,
        CallerContext caller,
        CapabilityInvocationContext context,
        CancellationToken cancellationToken)
    {
        var resolved = _registry.Resolve(capabilityName);
        if (!resolved.IsSuccess)
        {
            // A model asking for a tool that does not exist is routine - it is told so and moves on.
            return Result<CapabilityInvocation>.Failure(resolved.Error!);
        }

        var capability = resolved.Value;
        var descriptor = capability.Descriptor;

        // Opened before authorization, so a refusal is visible as something that was attempted
        // rather than as an absence. A capability that was denied is more interesting to watch
        // than one that ran.
        var activityId = _activity.Start(
            Activity.ActivityKind.Capability, descriptor.Name, descriptor.Risk.ToString());

        // The platform's own span. Model calls and HTTP requests were already traced; the thing
        // between them - a capability being authorized and run - was not, so a slow turn could not
        // be attributed without reading the database.
        using var span = Observability.WorkbenchTelemetry.Source.StartActivity(
            $"capability {descriptor.Name}", System.Diagnostics.ActivityKind.Internal);

        span?.SetTag("workbench.capability", descriptor.Name);
        span?.SetTag("workbench.risk", descriptor.Risk.ToString());
        span?.SetTag("workbench.tenant", caller.TenantId);

        // An approver may have changed the arguments. Substituted here, before anything reads them,
        // so authorization, policy, the hash, the audit entry and the execution all see the same
        // values - the ones a person actually agreed to.
        //
        // This matters because a workflow re-runs from the top when an approval arrives: the model
        // produces its original arguments again, and without this the edit would be discarded and
        // the action would run exactly as first proposed, having been shown to the approver as
        // edited. That is worse than refusing the edit outright.
        //
        // One query per capability call inside a run. Runs make a handful of these, and correctness
        // is worth more here than the round trip.
        if (context.WorkflowExecutionId is { } editedRunId)
        {
            var edited = await _approvalGate
                .FindEditedArgumentsAsync(editedRunId, descriptor.Name, cancellationToken)
                .ConfigureAwait(false);

            if (edited is not null)
            {
                try
                {
                    arguments = JsonDocument.Parse(edited).RootElement.Clone();
                }
                catch (JsonException ex)
                {
                    // Stored arguments that will not parse are a corrupt override, not a reason to
                    // fall back to the model's version: the approver's intent is unknown, and
                    // running the unedited call would be doing the thing they declined to approve.
                    _logger.LogError(
                        ex, "Edited arguments for {Capability} on run {RunId} could not be read.",
                        descriptor.Name, editedRunId);

                    return Result<CapabilityInvocation>.Failure(Error.Dependency(
                        "capability.edited_arguments_unreadable",
                        "The approved arguments for this action could not be read, so it was not run."));
                }
            }
        }

        var authorization = _authorizer.Authorize(descriptor, caller, context.AllowedCapabilities);
        if (!authorization.IsSuccess)
        {
            _activity.Finish(
                activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Denied,
                descriptor.Name, authorization.Error!.Code);

            await AuditAsync(caller, descriptor, context, "denied", authorization.Error!.Code, cancellationToken);
            await TraceAsync(caller, descriptor, context, arguments, "denied",
                authorization.Error!.Code, 0, null, cancellationToken);
            RecordOutcome(span, descriptor, caller, "denied", authorization.Error!.Code, 0);

            return Result<CapabilityInvocation>.Failure(authorization.Error!);
        }

        // Administrator policy, applied after the static checks and before anything runs.
        //
        // Second rather than first because it costs a database read: a caller who was never
        // permitted is refused by the cheap check above without touching the store. Policy can
        // only narrow what that check already allowed, so the order changes cost, not outcome.
        var allowed = await _policy
            .EvaluateAsync(descriptor, caller, arguments, cancellationToken)
            .ConfigureAwait(false);

        if (!allowed.IsSuccess)
        {
            _activity.Finish(
                activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Denied,
                descriptor.Name, allowed.Error!.Code);

            await AuditAsync(caller, descriptor, context, "denied", allowed.Error!.Code, cancellationToken);
            await TraceAsync(caller, descriptor, context, arguments, "denied", allowed.Error!.Code,
                0, null, cancellationToken);
            RecordOutcome(span, descriptor, caller, "denied", allowed.Error!.Code, 0);

            return Result<CapabilityInvocation>.Failure(allowed.Error!);
        }

        // The rules' conclusion combined with the authorizer's, taking the stricter of the two.
        //
        // This is the only place the two meet, and the direction is fixed: `Apply` can add an
        // approval requirement or refuse outright, and has no path by which it removes one. Policy
        // is configuration, and configuration is what somebody edits when a call keeps being
        // refused - so a rule engine able to loosen this floor would be a floor with an override
        // written next to it. A property test drives random rule sets at random calls and asserts
        // the outcome is never looser than what the authorizer decided.
        var effective = PolicyRuleEvaluator.Apply(authorization.Value, allowed.Value);

        if (!effective.IsSuccess)
        {
            _activity.Finish(
                activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Denied,
                descriptor.Name, effective.Error!.Code);

            await AuditAsync(caller, descriptor, context, "denied", effective.Error!.Code, cancellationToken);
            await TraceAsync(caller, descriptor, context, arguments, "denied", effective.Error!.Code,
                0, null, cancellationToken);
            RecordOutcome(span, descriptor, caller, "denied", effective.Error!.Code, 0);

            return Result<CapabilityInvocation>.Failure(effective.Error!);
        }

        ApprovalGrant? grant = null;

        if (effective.Value == AuthorizationOutcome.ApprovalRequired)
        {
            // The hash is computed from the arguments about to be executed, and matched against an
            // approval recorded for that exact hash. Approving one action therefore cannot
            // authorise a different one - the check is on what will happen, not on what was asked.
            var argumentsHash = ArgumentsHasher.Hash(arguments);

            grant = context.WorkflowExecutionId is { } executionId
                ? await _approvalGate
                    .FindGrantAsync(executionId, descriptor.Name, argumentsHash, cancellationToken)
                    .ConfigureAwait(false)
                : null;

            if (grant is null)
            {
                var approvalId = await RequestApprovalAsync(
                    descriptor, arguments, argumentsHash, caller, context, allowed.Value,
                    cancellationToken)
                    .ConfigureAwait(false);

                _activity.Finish(
                    activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Skipped,
                    descriptor.Name, "waiting for human approval");

                await AuditAsync(caller, descriptor, context, "approval_required", null, cancellationToken);

                // Traced with its arguments because those are precisely what the approver is being
                // asked about, and what the approval is hash-bound to.
                await TraceAsync(caller, descriptor, context, arguments, "approval_required", null,
                    0, null, cancellationToken);
                RecordOutcome(span, descriptor, caller, "approval_required", null, 0);

                return Result<CapabilityInvocation>.Success(new CapabilityInvocation(
                    Output: null,
                    Approval: new ApprovalRequest(
                        approvalId,
                        descriptor.Name,
                        context.Rationale ?? "No rationale supplied.",
                        arguments,
                        descriptor.Risk,
                        descriptor.Description),
                    DurationMs: 0,
                    Truncated: false));
            }

            _logger.LogInformation(
                "Capability {Capability} proceeding under approval {ApprovalId} granted by {DecidedBy}.",
                descriptor.Name, grant.ApprovalId, grant.DecidedBy);
        }

        // Writes inside a run are guarded against happening twice.
        //
        // Recovery here is re-execution: a run whose process died is reclaimed and started again
        // from the top. That is harmless for a read. For a write it is the difference between
        // recording an incident once and recording it twice - and the approval gate only covers
        // the high-risk ones, because an approval is consumed after the effect. A LowRiskWrite had
        // nothing at all.
        //
        // Keyed on the run, the capability and the arguments: the same capability called with
        // different arguments is a different action, not a retry.
        var idempotencyKey = descriptor.IsWrite && context.WorkflowExecutionId is { } runId
            ? (Run: runId, Hash: ArgumentsHasher.Hash(arguments))
            : default((Guid Run, string Hash)?);

        if (idempotencyKey is { } key)
        {
            var already = await _idempotency
                .FindAsync(key.Run, caller.TenantId, descriptor.Name, key.Hash, cancellationToken)
                .ConfigureAwait(false);

            if (already is not null)
            {
                _logger.LogInformation(
                    "Capability {Capability} already ran in run {Run} with these arguments; replaying its result.",
                    descriptor.Name, key.Run);

                _activity.Finish(
                    activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Skipped,
                    descriptor.Name, "already performed in this run");

                await AuditAsync(caller, descriptor, context, "succeeded", "capability.replayed", cancellationToken);

                // The first call's result, not a note saying it already happened. The model asked a
                // question and got an answer; a resumed run should see the same answer.
                return Result<CapabilityInvocation>.Success(new CapabilityInvocation(
                    new CapabilityOutput(already, already),
                    Approval: null,
                    DurationMs: 0,
                    Truncated: false));
            }
        }

        // Every capability runs under its own timeout, linked to the caller token so a cancelled
        // request stops downstream work rather than orphaning it.
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(descriptor.Timeout);

        var stopwatch = Stopwatch.StartNew();

        try
        {
            var result = await capability
                .ExecuteAsync(arguments, caller, timeoutSource.Token)
                .ConfigureAwait(false);

            stopwatch.Stop();

            if (!result.IsSuccess)
            {
                _activity.Finish(
                    activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Failed,
                    descriptor.Name, result.Error!.Code, stopwatch.ElapsedMilliseconds);

                await AuditAsync(caller, descriptor, context, "failed", result.Error!.Code, cancellationToken);
                await TraceAsync(caller, descriptor, context, arguments, "failed", result.Error!.Code,
                    stopwatch.ElapsedMilliseconds, result.Error!.Message, cancellationToken);
                RecordOutcome(span, descriptor, caller, "failed", result.Error!.Code,
                    stopwatch.ElapsedMilliseconds);

                return Result<CapabilityInvocation>.Failure(result.Error!);
            }

            var (output, truncated) = BoundResult(result.Value, descriptor.Name);

            // Recorded immediately after the effect, before anything else can fail. A write that
            // happened and was not recorded is exactly the case that gets repeated.
            if (idempotencyKey is { } recordKey)
            {
                await _idempotency
                    .RecordAsync(
                        recordKey.Run, caller.TenantId, descriptor.Name, recordKey.Hash,
                        output.Summary, CancellationToken.None)
                    .ConfigureAwait(false);
            }

            // Consumed only after the effect has actually happened, so a single approval cannot
            // authorise a second execution - which is what stops a retry from silently repeating
            // a destructive action.
            if (grant is not null)
            {
                await _approvalGate.ConsumeAsync(grant.ApprovalId, CancellationToken.None)
                    .ConfigureAwait(false);
            }

            _activity.Finish(
                activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Succeeded,
                descriptor.Name, output.Summary, stopwatch.ElapsedMilliseconds);

            await AuditAsync(caller, descriptor, context, "succeeded", null, cancellationToken);
            await TraceAsync(caller, descriptor, context, arguments, "succeeded", null,
                stopwatch.ElapsedMilliseconds, output.Summary, cancellationToken);
            RecordOutcome(span, descriptor, caller, "succeeded", null, stopwatch.ElapsedMilliseconds);

            return Result<CapabilityInvocation>.Success(
                new CapabilityInvocation(output, Approval: null, stopwatch.ElapsedMilliseconds, truncated));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The capability timed out rather than the caller cancelling.
            stopwatch.Stop();
            _activity.Finish(
                activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Failed,
                descriptor.Name, "timed out", stopwatch.ElapsedMilliseconds);

            await AuditAsync(caller, descriptor, context, "timed_out", null, cancellationToken);
            await TraceAsync(caller, descriptor, context, arguments, "timed_out", null,
                stopwatch.ElapsedMilliseconds, null, cancellationToken);
            RecordOutcome(span, descriptor, caller, "timed_out", null, stopwatch.ElapsedMilliseconds);

            return Result<CapabilityInvocation>.Failure(Error.Timeout(
                $"{descriptor.Name}.timeout",
                $"'{descriptor.Name}' did not complete within {descriptor.Timeout.TotalSeconds:N0} seconds."));
        }
        catch (Exception ex)
        {
            // Detail is logged internally; the caller and the model receive a safe message only,
            // so an exception cannot leak a connection string or an internal hostname.
            stopwatch.Stop();
            _logger.LogError(ex, "Capability {Capability} failed unexpectedly.", descriptor.Name);
            _activity.Finish(
                activityId, Activity.ActivityKind.Capability, Activity.ActivityStatus.Failed,
                descriptor.Name, "failed", stopwatch.ElapsedMilliseconds);

            await AuditAsync(caller, descriptor, context, "error", null, CancellationToken.None);

            return Result<CapabilityInvocation>.Failure(Error.Dependency(
                $"{descriptor.Name}.failed", $"'{descriptor.Name}' could not be completed."));
        }
    }

    /// <summary>
    /// Records the pending approval, storing the canonical arguments alongside their hash.
    ///
    /// Both are persisted on purpose: the canonical form is what a human is shown and must be able
    /// to read, and the hash is what the execution check matches. Storing only the hash would make
    /// the approval unreviewable; storing only the arguments would make the match depend on
    /// re-canonicalising identically at a later moment.
    /// </summary>
    private async Task<Guid> RequestApprovalAsync(
        CapabilityDescriptor descriptor,
        JsonElement arguments,
        string argumentsHash,
        CallerContext caller,
        CapabilityInvocationContext context,
        PolicyDecision policy,
        CancellationToken cancellationToken)
    {
        if (context.WorkflowExecutionId is not { } executionId)
        {
            // A capability needing approval cannot be invoked outside a workflow run, because
            // there would be nothing durable to attach the decision to and nothing to resume.
            throw new InvalidOperationException(
                $"'{descriptor.Name}' requires approval and can only be invoked within a workflow run.");
        }

        return await _approvalGate.RequestAsync(
            executionId,
            caller,
            descriptor.Name,
            descriptor.Risk,
            ArgumentsHasher.Canonicalise(arguments),
            argumentsHash,
            context.Rationale ?? "No rationale supplied.",
            descriptor.Description,
            policy.ApprovalsRequired,
            policy.ApproverRole,
            policy.TimeoutAction,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Caps tool output so a large result cannot blow up the prompt, the context window, or the
    /// cost of the remaining workflow. Truncation is reported so the model is told the result is
    /// partial rather than silently reasoning over a fragment.
    /// </summary>
    private (CapabilityOutput Output, bool Truncated) BoundResult(CapabilityOutput output, string capabilityName)
    {
        var maxBytes = _limits.CurrentValue.MaxToolResultBytes;
        var json = JsonSerializer.Serialize(output.Data, CapabilityJson.Options);

        if (json.Length <= maxBytes)
        {
            return (output, false);
        }

        _logger.LogWarning(
            "Capability {Capability} produced {Size} bytes, truncated to {Limit}.",
            capabilityName, json.Length, maxBytes);

        var truncated = new
        {
            truncated = true,
            note = "The result was too large to return in full. Narrow the query and call again.",
            preview = json[..maxBytes]
        };

        return (output with { Data = truncated }, true);
    }

    /// <summary>
    /// Records the outcome as telemetry: a duration for everything, and a refusal counter for the
    /// two ways a call is turned away.
    /// </summary>
    private static void RecordOutcome(
        System.Diagnostics.Activity? span,
        CapabilityDescriptor descriptor,
        CallerContext caller,
        string outcome,
        string? reasonCode,
        long durationMs)
    {
        var tags = new System.Diagnostics.TagList
        {
            { "workbench.capability", descriptor.Name },
            { "workbench.outcome", outcome },
            { "tenant", caller.TenantId }
        };

        Observability.WorkbenchTelemetry.CapabilityDuration.Record(durationMs, tags);

        if (outcome is "denied")
        {
            var denialTags = new System.Diagnostics.TagList
            {
                { "workbench.capability", descriptor.Name },
                { "workbench.reason", reasonCode ?? "unknown" },
                { "tenant", caller.TenantId }
            };

            Observability.WorkbenchTelemetry.CapabilityDenied.Add(1, denialTags);
        }

        if (outcome is "approval_required")
        {
            Observability.WorkbenchTelemetry.ApprovalsRequested.Add(1, tags);
        }

        span?.SetTag("workbench.outcome", outcome);

        if (reasonCode is not null)
        {
            span?.SetTag("workbench.reason", reasonCode);
        }

        // A refusal is not an error. Marking one as a failed span would fill an error dashboard
        // with the platform working correctly, and hide the faults that actually need attention.
        span?.SetStatus(
            outcome is "failed" or "error" or "timed_out"
                ? System.Diagnostics.ActivityStatusCode.Error
                : System.Diagnostics.ActivityStatusCode.Ok);
    }

    /// <summary>
    /// Records what this call was given and what it returned.
    ///
    /// Separate from the audit deliberately. The audit is permanent and payload-free; this holds
    /// the arguments, is off unless enabled, and expires. Serialisation is skipped entirely when
    /// tracing is off, so the cost of the feature when unused is one boolean.
    /// </summary>
    private Task TraceAsync(
        CallerContext caller,
        CapabilityDescriptor descriptor,
        CapabilityInvocationContext context,
        JsonElement arguments,
        string status,
        string? reasonCode,
        long durationMs,
        string? output,
        CancellationToken cancellationToken)
    {
        if (!_trace.Enabled)
        {
            return Task.CompletedTask;
        }

        return _trace.WriteAsync(new Tracing.TraceStep
        {
            CorrelationId = caller.CorrelationId,
            TenantId = caller.TenantId,
            WorkflowExecutionId = context.WorkflowExecutionId,
            Kind = Domain.Entities.TraceKind.Capability,
            Name = descriptor.Name,
            Input = arguments.ValueKind == JsonValueKind.Undefined ? null : arguments.GetRawText(),
            Output = output,
            Status = status,
            ReasonCode = reasonCode,
            DurationMs = durationMs
        }, cancellationToken);
    }

    private Task AuditAsync(
        CallerContext caller,
        CapabilityDescriptor descriptor,
        CapabilityInvocationContext context,
        string result,
        string? reasonCode,
        CancellationToken cancellationToken) =>
        _audit.WriteAsync(new AuditEntry
        {
            CorrelationId = caller.CorrelationId,
            TenantId = caller.TenantId,
            UserId = caller.UserId,
            Action = descriptor.Name,
            Resource = context.WorkflowId,
            Tool = descriptor.Name,
            Risk = descriptor.Risk,
            Result = result,
            ReasonCode = reasonCode,
            TimestampUtc = DateTimeOffset.UtcNow
        }, cancellationToken);
}

/// <param name="AllowedCapabilities">Workflow-declared allow-list; null means unrestricted by workflow.</param>
/// <param name="WorkflowExecutionId">
/// The run this call belongs to. Required for any capability that needs approval, because an
/// approval is recorded against a specific run - there is deliberately no way to approve an action
/// in the abstract.
/// </param>
/// <param name="Rationale">Model-stated reason, surfaced to the approver as an unverified claim.</param>
public sealed record CapabilityInvocationContext(
    string? WorkflowId = null,
    IReadOnlySet<string>? AllowedCapabilities = null,
    Guid? WorkflowExecutionId = null,
    string? Rationale = null,
    string? IdempotencyKey = null);
