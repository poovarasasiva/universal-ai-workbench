using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Tracing;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Capabilities;

public class CapabilityInvokerTests
{
    private static readonly Guid ExecutionId = Guid.Parse("01a09999-0000-7000-8000-000000000001");

    private static readonly CallerContext Caller = new()
    {
        TenantId = "acme",
        UserId = "user-1",
        CorrelationId = "corr-1",
        Permissions = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.OrderRead,
            Permissions.OrderWrite,
            Permissions.HighRiskExecute
        }
    };

    [Fact]
    public async Task Executes_AndAudits_WhenAuthorized()
    {
        var audit = new RecordingAuditSink();
        var capability = new StubCapability(RiskLevel.Read, Permissions.OrderRead);
        var invoker = Create(capability, audit);

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name, Arguments(), Caller, new CapabilityInvocationContext(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequiresApproval.Should().BeFalse();
        capability.Executed.Should().BeTrue();
        audit.Entries.Should().ContainSingle(entry => entry.Result == "succeeded");
    }

    [Fact]
    public async Task DoesNotExecute_AndAuditsTheDenial_WhenUnauthorized()
    {
        // The audit trail must record refusals, not only successes: a stream of denials is the
        // signal that something is probing the tool surface.
        var audit = new RecordingAuditSink();
        var capability = new StubCapability(RiskLevel.Read, Permissions.AdminManage);
        var invoker = Create(capability, audit);

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name, Arguments(), Caller, new CapabilityInvocationContext(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        capability.Executed.Should().BeFalse();
        audit.Entries.Should().ContainSingle(entry => entry.Result == "denied");
    }

    [Fact]
    public async Task DoesNotExecute_WhenApprovalIsRequiredButNotYetGranted()
    {
        // The decisive property: a high-risk action returns an approval request and the handler
        // has NOT run. The effect must not have happened by the time a human is asked about it.
        var audit = new RecordingAuditSink();
        var capability = new StubCapability(RiskLevel.HighRiskWrite, Permissions.OrderWrite);
        var invoker = Create(capability, audit, gate: new FakeApprovalGate());

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            Arguments(),
            Caller,
            new CapabilityInvocationContext(
                WorkflowExecutionId: ExecutionId, Rationale: "The user asked me to."),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequiresApproval.Should().BeTrue();
        result.Value.Approval!.Risk.Should().Be(RiskLevel.HighRiskWrite);
        result.Value.Output.Should().BeNull();
        capability.Executed.Should().BeFalse();
        audit.Entries.Should().ContainSingle(entry => entry.Result == "approval_required");
    }

    [Fact]
    public async Task Executes_WhenApprovalHasBeenGrantedForTheseExactArguments()
    {
        var capability = new StubCapability(RiskLevel.HighRiskWrite, Permissions.OrderWrite);
        var gate = new FakeApprovalGate();
        gate.Grant(ExecutionId, capability.Descriptor.Name, ArgumentsHasher.Hash(Arguments()));

        var invoker = Create(capability, new RecordingAuditSink(), gate: gate);

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            Arguments(),
            Caller,
            new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId),
            CancellationToken.None);

        result.Value.RequiresApproval.Should().BeFalse();
        capability.Executed.Should().BeTrue();

        // Consumed after the effect, so the same approval cannot authorise a second execution.
        gate.Consumed.Should().ContainSingle();
    }

    [Fact]
    public async Task DoesNotExecute_WhenApprovalWasGrantedForDifferentArguments()
    {
        // The heart of the design. An approval for "cancel ORD-1005" must not authorise
        // "cancel ORD-1001". Without the argument binding, an approval degrades into a general
        // permission slip, and consent obtained for a harmless action would cover a damaging one.
        var capability = new StubCapability(RiskLevel.HighRiskWrite, Permissions.OrderWrite);
        var gate = new FakeApprovalGate();

        var approved = JsonSerializer.Deserialize<JsonElement>(Json("ORD-1005"));
        gate.Grant(ExecutionId, capability.Descriptor.Name, ArgumentsHasher.Hash(approved));

        var invoker = Create(capability, new RecordingAuditSink(), gate: gate);
        var substituted = JsonSerializer.Deserialize<JsonElement>(Json("ORD-1001"));

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            substituted,
            Caller,
            new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId),
            CancellationToken.None);

        result.Value.RequiresApproval.Should().BeTrue();
        capability.Executed.Should().BeFalse();
    }

    [Fact]
    public async Task MatchesAnApproval_RegardlessOfPropertyOrder()
    {
        // Canonical hashing. The same logical arguments must match even when serialized in a
        // different order, or an approval would fail against its own action for cosmetic reasons.
        var capability = new StubCapability(RiskLevel.HighRiskWrite, Permissions.OrderWrite);
        var gate = new FakeApprovalGate();

        var approved = JsonSerializer.Deserialize<JsonElement>(
            "{\"orderCode\":\"ORD-1005\",\"reason\":\"duplicate\"}");
        gate.Grant(ExecutionId, capability.Descriptor.Name, ArgumentsHasher.Hash(approved));

        var reordered = JsonSerializer.Deserialize<JsonElement>(
            "{\"reason\":\"duplicate\",\"orderCode\":\"ORD-1005\"}");

        var invoker = Create(capability, new RecordingAuditSink(), gate: gate);

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            reordered,
            Caller,
            new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId),
            CancellationToken.None);

        capability.Executed.Should().BeTrue();
        result.Value.RequiresApproval.Should().BeFalse();
    }

    [Fact]
    public async Task ReturnsNotFound_ForAnUnknownCapability()
    {
        var invoker = Create(new StubCapability(RiskLevel.Read, Permissions.OrderRead), new RecordingAuditSink());

        var result = await invoker.InvokeAsync(
            "no_such_tool", Arguments(), Caller, new CapabilityInvocationContext(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Fact]
    public async Task TruncatesOversizedResults_AndSaysSo()
    {
        // Silently truncating would leave the model reasoning over a fragment while believing it
        // had the whole result, so the truncation is reported rather than hidden.
        var capability = new StubCapability(
            RiskLevel.Read, Permissions.OrderRead, payload: new string('x', 5_000));

        var invoker = Create(capability, new RecordingAuditSink(), maxToolResultBytes: 512);

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name, Arguments(), Caller, new CapabilityInvocationContext(), CancellationToken.None);

        result.Value.Truncated.Should().BeTrue();
        JsonSerializer.Serialize(result.Value.Output!.Data).Should().Contain("truncated");
    }

    [Fact]
    public async Task ConvertsAHandlerTimeoutIntoATimeoutError()
    {
        var capability = new SlowCapability(TimeSpan.FromSeconds(30));
        var invoker = Create(capability, new RecordingAuditSink());

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name, Arguments(), Caller, new CapabilityInvocationContext(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(ErrorKind.Timeout);
    }

    [Fact]
    public async Task RejectsArgumentsThatFailSchemaValidation_BeforeReachingTheHandler()
    {
        var capability = new ValidatingCapability();
        var invoker = Create(capability, new RecordingAuditSink());

        var badArguments = JsonSerializer.Deserialize<JsonElement>("{\"orderCode\":\"\"}");

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name, badArguments, Caller, new CapabilityInvocationContext(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(ErrorKind.Validation);
        capability.Executed.Should().BeFalse();
    }

    [Fact]
    public async Task TracesTheArguments_AndTheResult_WhenTracingIsOn()
    {
        // The whole point of a trace, and the thing the audit trail deliberately will not do.
        // Without the arguments, "why did the agent do that?" has no answer.
        var trace = new RecordingTraceSink(enabled: true);
        var capability = new StubCapability(RiskLevel.Read, Permissions.OrderRead);
        var invoker = Create(capability, new RecordingAuditSink(), trace: trace);

        await invoker.InvokeAsync(
            capability.Descriptor.Name,
            JsonSerializer.Deserialize<JsonElement>(Json("ORD-1001")),
            Caller,
            new CapabilityInvocationContext(),
            CancellationToken.None);

        var step = trace.Steps.Should().ContainSingle().Subject;
        step.Status.Should().Be("succeeded");
        step.Name.Should().Be(capability.Descriptor.Name);
        step.Input.Should().Contain("ORD-1001");
        step.CorrelationId.Should().Be(Caller.CorrelationId);
        step.TenantId.Should().Be(Caller.TenantId);
    }

    [Fact]
    public async Task TracesARefusal_WithItsReasonCode()
    {
        // A refused call is more interesting than a successful one: it says something tried to do
        // a thing it was not allowed to, and what it was trying to do it with.
        var trace = new RecordingTraceSink(enabled: true);
        var capability = new StubCapability(RiskLevel.Read, Permissions.AdminManage);
        var invoker = Create(capability, new RecordingAuditSink(), trace: trace);

        await invoker.InvokeAsync(
            capability.Descriptor.Name,
            JsonSerializer.Deserialize<JsonElement>(Json("ORD-1001")),
            Caller,
            new CapabilityInvocationContext(),
            CancellationToken.None);

        var step = trace.Steps.Should().ContainSingle().Subject;
        step.Status.Should().Be("denied");
        step.ReasonCode.Should().NotBeNullOrEmpty();
        step.Input.Should().Contain("ORD-1001");
    }

    [Fact]
    public async Task WritesNoTrace_WhenTracingIsOff()
    {
        // Off is the default. The cost of the feature when unused should be one boolean, not a
        // serialised payload thrown away.
        var trace = new RecordingTraceSink(enabled: false);
        var capability = new StubCapability(RiskLevel.Read, Permissions.OrderRead);
        var invoker = Create(capability, new RecordingAuditSink(), trace: trace);

        await invoker.InvokeAsync(
            capability.Descriptor.Name, Arguments(), Caller,
            new CapabilityInvocationContext(), CancellationToken.None);

        trace.Steps.Should().BeEmpty();
    }

    [Fact]
    public async Task StillAudits_WhenTracingIsOff()
    {
        // The two are independent on purpose. Tracing is a switch; auditing is not.
        var audit = new RecordingAuditSink();
        var capability = new StubCapability(RiskLevel.Read, Permissions.OrderRead);
        var invoker = Create(capability, audit, trace: new RecordingTraceSink(enabled: false));

        await invoker.InvokeAsync(
            capability.Descriptor.Name, Arguments(), Caller,
            new CapabilityInvocationContext(), CancellationToken.None);

        audit.Entries.Should().ContainSingle(entry => entry.Result == "succeeded");
    }

    [Fact]
    public async Task AWriteDoesNotHappenTwiceWhenARunIsReExecuted()
    {
        // The reason this exists. Recovery in this platform is re-execution: a run whose process
        // died is reclaimed and started again from the top. For a read that is harmless; for a
        // write it is the difference between recording an incident once and recording it twice.
        var idempotency = new InMemoryIdempotencyStore();
        var capability = new StubCapability(RiskLevel.LowRiskWrite, Permissions.OrderWrite);
        var invoker = Create(capability, new RecordingAuditSink(), idempotency: idempotency);

        var context = new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId);
        var arguments = JsonSerializer.Deserialize<JsonElement>(Json("ORD-1001"));

        var first = await invoker.InvokeAsync(
            capability.Descriptor.Name, arguments, Caller, context, CancellationToken.None);

        var second = await invoker.InvokeAsync(
            capability.Descriptor.Name, arguments, Caller, context, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();

        // Happened once, reported twice.
        capability.ExecutionCount.Should().Be(1);
    }

    [Fact]
    public async Task TheReplayReturnsTheOriginalResult_NotANoteSayingItAlreadyRan()
    {
        // The model asked a question and got an answer. A resumed run should see the same answer,
        // not a message about bookkeeping it has no way to act on.
        var idempotency = new InMemoryIdempotencyStore();
        var capability = new StubCapability(RiskLevel.LowRiskWrite, Permissions.OrderWrite);
        var invoker = Create(capability, new RecordingAuditSink(), idempotency: idempotency);

        var context = new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId);
        var arguments = JsonSerializer.Deserialize<JsonElement>(Json("ORD-1001"));

        var first = await invoker.InvokeAsync(
            capability.Descriptor.Name, arguments, Caller, context, CancellationToken.None);

        var second = await invoker.InvokeAsync(
            capability.Descriptor.Name, arguments, Caller, context, CancellationToken.None);

        second.Value.Output!.Summary.Should().Be(first.Value.Output!.Summary);
    }

    [Fact]
    public async Task DifferentArgumentsAreADifferentAction_NotARetry()
    {
        // Cancelling ORD-1001 and cancelling ORD-1002 are two things that should both happen.
        // Keying on the capability alone would silently drop the second.
        var idempotency = new InMemoryIdempotencyStore();
        var capability = new StubCapability(RiskLevel.LowRiskWrite, Permissions.OrderWrite);
        var invoker = Create(capability, new RecordingAuditSink(), idempotency: idempotency);

        var context = new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId);

        await invoker.InvokeAsync(
            capability.Descriptor.Name,
            JsonSerializer.Deserialize<JsonElement>(Json("ORD-1001")),
            Caller, context, CancellationToken.None);

        await invoker.InvokeAsync(
            capability.Descriptor.Name,
            JsonSerializer.Deserialize<JsonElement>(Json("ORD-1002")),
            Caller, context, CancellationToken.None);

        capability.ExecutionCount.Should().Be(2);
    }

    [Fact]
    public async Task ReadsAreNotDeduplicated()
    {
        // A read has no effect to repeat, and suppressing the second one would return stale data
        // to a run that deliberately asked again - which is a correctness bug dressed as safety.
        var idempotency = new InMemoryIdempotencyStore();
        var capability = new StubCapability(RiskLevel.Read, Permissions.OrderRead);
        var invoker = Create(capability, new RecordingAuditSink(), idempotency: idempotency);

        var context = new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId);
        var arguments = JsonSerializer.Deserialize<JsonElement>(Json("ORD-1001"));

        await invoker.InvokeAsync(capability.Descriptor.Name, arguments, Caller, context, CancellationToken.None);
        await invoker.InvokeAsync(capability.Descriptor.Name, arguments, Caller, context, CancellationToken.None);

        capability.ExecutionCount.Should().Be(2);
        idempotency.RecordCount.Should().Be(0);
    }

    [Fact]
    public async Task AWriteOutsideARunIsNotDeduplicated()
    {
        // Idempotency is scoped to a run because that is the thing that gets re-executed. A chat
        // turn has no run to be replayed within, and suppressing a repeat there would mean a user
        // who deliberately asked twice got one answer.
        var idempotency = new InMemoryIdempotencyStore();
        var capability = new StubCapability(RiskLevel.LowRiskWrite, Permissions.OrderWrite);
        var invoker = Create(capability, new RecordingAuditSink(), idempotency: idempotency);

        var arguments = JsonSerializer.Deserialize<JsonElement>(Json("ORD-1001"));

        await invoker.InvokeAsync(
            capability.Descriptor.Name, arguments, Caller,
            new CapabilityInvocationContext(), CancellationToken.None);

        await invoker.InvokeAsync(
            capability.Descriptor.Name, arguments, Caller,
            new CapabilityInvocationContext(), CancellationToken.None);

        capability.ExecutionCount.Should().Be(2);
    }


    [Fact]
    public async Task ARuleTurnsAReadIntoAnApproval_AndCarriesItsTermsToTheGate()
    {
        // The brief's own case: a refund over a threshold needs two approvers. The capability is
        // Read here on purpose - the authorizer would have let it straight through, so anything
        // that stops it came from the rule.
        var audit = new RecordingAuditSink();
        var gate = new FakeApprovalGate();
        var capability = new StubCapability(RiskLevel.Read, Permissions.OrderRead);

        var rule = new PolicyRule(
            "large refunds need two managers",
            [new PolicyCondition("argument.amount", PolicyOperator.GreaterThan, "5000")],
            PolicyEffect.Escalate,
            ApproverRole: Roles.Admin,
            ApprovalsRequired: 2);

        var invoker = Create(
            capability, audit, gate: gate,
            policies: new FixedPolicyStore(capability.Descriptor.Name, [rule]));

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            JsonSerializer.Deserialize<JsonElement>("""{"amount": 50000}"""),
            Caller,
            new CapabilityInvocationContext(
                WorkflowExecutionId: ExecutionId, Rationale: "The user asked me to."),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequiresApproval.Should().BeTrue();
        capability.Executed.Should().BeFalse();

        // The terms have to survive the journey. A rule demanding two approvers that reaches the
        // gate as one is the failure this asserts against, and it would be invisible from the
        // policy screen.
        gate.Requested.Should().ContainSingle()
            .Which.Should().Be((capability.Descriptor.Name, 2, Roles.Admin));
    }

    [Fact]
    public async Task TheSameRuleLeavesASmallerCallAlone()
    {
        // The other half. A gate that stopped everything would pass the test above too.
        var audit = new RecordingAuditSink();
        var gate = new FakeApprovalGate();
        var capability = new StubCapability(RiskLevel.Read, Permissions.OrderRead);

        var rule = new PolicyRule(
            "large refunds need two managers",
            [new PolicyCondition("argument.amount", PolicyOperator.GreaterThan, "5000")],
            PolicyEffect.Escalate,
            ApproverRole: Roles.Admin,
            ApprovalsRequired: 2);

        var invoker = Create(
            capability, audit, gate: gate,
            policies: new FixedPolicyStore(capability.Descriptor.Name, [rule]));

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            JsonSerializer.Deserialize<JsonElement>("""{"amount": 100}"""),
            Caller,
            new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequiresApproval.Should().BeFalse();
        capability.Executed.Should().BeTrue();
        gate.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task ADenyRuleRefusesWhatTheAuthorizerPermitted()
    {
        var audit = new RecordingAuditSink();
        var capability = new StubCapability(RiskLevel.Read, Permissions.OrderRead);

        var rule = new PolicyRule("no refunds today", [], PolicyEffect.Deny);

        var invoker = Create(
            capability, audit,
            policies: new FixedPolicyStore(capability.Descriptor.Name, [rule]));

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name, Arguments(), Caller,
            new CapabilityInvocationContext(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("capability.policy_denied");
        capability.Executed.Should().BeFalse();

        // Refused is audited as carefully as done. A denial nobody can see later is a decision
        // that effectively did not happen.
        audit.Entries.Should().ContainSingle(entry => entry.Result == "denied");
    }

    [Fact]
    public async Task ExecutesTheArgumentsAPersonApproved_NotTheOnesTheModelProposed()
    {
        // The workflow re-runs from the top once an approval arrives, so the model proposes its
        // original arguments again. If the invoker used those, an approver who corrected the order
        // code would have watched the screen accept their edit and then seen the original order
        // cancelled - the failure mode this substitution exists to prevent.
        var audit = new RecordingAuditSink();
        var gate = new FakeApprovalGate();
        var capability = new StubCapability(RiskLevel.HighRiskWrite, Permissions.OrderWrite);

        var approved = Json("ORD-9999");
        gate.Edits[capability.Descriptor.Name] = approved;

        // The grant is bound to the hash of the EDITED arguments, as the store records it.
        gate.Grant(
            ExecutionId,
            capability.Descriptor.Name,
            ArgumentsHasher.Hash(JsonSerializer.Deserialize<JsonElement>(approved)));

        var invoker = Create(capability, audit, gate: gate);

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            // What the model asked for, which is not what was approved.
            JsonSerializer.Deserialize<JsonElement>(Json("ORD-1005")),
            Caller,
            new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequiresApproval.Should().BeFalse();
        capability.Executed.Should().BeTrue();

        capability.ReceivedArguments.Should().Contain("ORD-9999");
        capability.ReceivedArguments.Should().NotContain("ORD-1005");
    }

    [Fact]
    public async Task RefusesRatherThanFallingBackWhenTheApprovedArgumentsAreUnreadable()
    {
        // Falling back to the model's arguments would mean running the thing the approver declined
        // to approve. Refusing is the only safe direction when their intent cannot be recovered.
        var audit = new RecordingAuditSink();
        var gate = new FakeApprovalGate();
        var capability = new StubCapability(RiskLevel.HighRiskWrite, Permissions.OrderWrite);

        gate.Edits[capability.Descriptor.Name] = "{ this is not json";

        var invoker = Create(capability, audit, gate: gate);

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            JsonSerializer.Deserialize<JsonElement>(Json("ORD-1005")),
            Caller,
            new CapabilityInvocationContext(WorkflowExecutionId: ExecutionId),
            CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("capability.edited_arguments_unreadable");
        capability.Executed.Should().BeFalse();
    }

    private static string Json(string orderCode) => "{\"orderCode\":\"" + orderCode + "\"}";

    private static JsonElement Arguments() => JsonSerializer.Deserialize<JsonElement>("{}");

    private static CapabilityInvoker Create(
        ICapability capability,
        IAuditSink audit,
        int maxToolResultBytes = 32_768,
        IApprovalGate? gate = null,
        IExecutionTraceSink? trace = null,
        ICapabilityIdempotencyStore? idempotency = null,
        ICapabilityPolicyStore? policies = null) =>
        new(new CapabilityRegistry([new StaticCapabilitySource([capability])]),
            new CapabilityAuthorizer(new StaticOptionsMonitor<SecurityOptions>(new SecurityOptions())),
            gate ?? new FakeApprovalGate(),
            audit,
            // Tracing off unless a test asks for it, which is the production default too.
            trace ?? new DisabledTraceSink(),
            idempotency ?? new NoIdempotencyStore(),
            new StaticOptionsMonitor<WorkflowOptions>(new WorkflowOptions { MaxToolResultBytes = maxToolResultBytes }),
            // An empty policy store: unconfigured means unrestricted, so these tests exercise the
            // static authorization path without policy interfering. Policy has its own tests.
            new CapabilityPolicyEvaluator(
                policies ?? new EmptyPolicyStore(),
                NullLogger<CapabilityPolicyEvaluator>.Instance),
            // A real recorder rather than a stub: it is designed never to throw and never to
            // block, and a test that used a fake would stop proving that.
            new UniversalAIWorkbench.Application.Activity.ActivityRecorder(),
            NullLogger<CapabilityInvoker>.Instance);
}

/// <summary>In-memory approval gate, keyed exactly as the database-backed store keys grants.</summary>
internal sealed class FakeApprovalGate : IApprovalGate
{
    private readonly HashSet<string> _grants = new(StringComparer.Ordinal);

    public List<Guid> Consumed { get; } = [];

    /// <summary>What the invoker asked for, so a test can check the rule's terms actually arrive.</summary>
    public List<(string Capability, int ApprovalsRequired, string? ApproverRole)> Requested { get; } = [];

    public void Grant(Guid executionId, string capabilityName, string argumentsHash) =>
        _grants.Add(Key(executionId, capabilityName, argumentsHash));

    public Task<ApprovalGrant?> FindGrantAsync(
        Guid workflowExecutionId, string capabilityName, string argumentsHash, CancellationToken cancellationToken) =>
        Task.FromResult(_grants.Contains(Key(workflowExecutionId, capabilityName, argumentsHash))
            ? new ApprovalGrant(Guid.CreateVersion7(), "approver", DateTimeOffset.UtcNow)
            : null);

    public Task<Guid> RequestAsync(
        Guid workflowExecutionId,
        CallerContext caller,
        string capabilityName,
        RiskLevel risk,
        string arguments,
        string argumentsHash,
        string rationale,
        string expectedEffect,
        int approvalsRequired,
        string? approverRole,
        PolicyTimeoutAction timeoutAction,
        CancellationToken cancellationToken)
    {
        Requested.Add((capabilityName, approvalsRequired, approverRole));
        return Task.FromResult(Guid.CreateVersion7());
    }

    public Task ConsumeAsync(Guid approvalId, CancellationToken cancellationToken)
    {
        Consumed.Add(approvalId);
        return Task.CompletedTask;
    }

    /// <summary>Arguments an approver substituted, keyed by capability. Set by a test.</summary>
    public Dictionary<string, string> Edits { get; } = new(StringComparer.Ordinal);

    public Task<string?> FindEditedArgumentsAsync(
        Guid workflowExecutionId, string capabilityName, CancellationToken cancellationToken) =>
        Task.FromResult(Edits.GetValueOrDefault(capabilityName));

    public Task<Result> ReviseAsync(
        Guid approvalId,
        string arguments,
        string argumentsHash,
        int approvalsRequired,
        string? approverRole,
        CallerContext editor,
        CancellationToken cancellationToken) => Task.FromResult(Result.Success());

    private static string Key(Guid executionId, string capabilityName, string argumentsHash) =>
        $"{executionId:N}|{capabilityName}|{argumentsHash}";
}

internal sealed class RecordingAuditSink : IAuditSink
{
    public List<AuditEntry> Entries { get; } = [];

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Remembers nothing, which is the right default for tests about the gate rather than about
/// recovery. A store that remembered would make the second call in a test silently a replay.
/// </summary>
internal sealed class NoIdempotencyStore : ICapabilityIdempotencyStore
{
    public Task<string?> FindAsync(
        Guid workflowExecutionId, string tenantId, string capabilityName, string argumentsHash,
        CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public Task<bool> RecordAsync(
        Guid workflowExecutionId, string tenantId, string capabilityName, string argumentsHash,
        string? result, CancellationToken cancellationToken) => Task.FromResult(true);
}

/// <summary>An in-memory store, for the tests that are about recovery.</summary>
internal sealed class InMemoryIdempotencyStore : ICapabilityIdempotencyStore
{
    private readonly Dictionary<string, string?> _seen = [];

    public int RecordCount { get; private set; }

    public Task<string?> FindAsync(
        Guid workflowExecutionId, string tenantId, string capabilityName, string argumentsHash,
        CancellationToken cancellationToken) =>
        Task.FromResult(_seen.TryGetValue(Key(workflowExecutionId, capabilityName, argumentsHash), out var result)
            ? result ?? string.Empty
            : null);

    public Task<bool> RecordAsync(
        Guid workflowExecutionId, string tenantId, string capabilityName, string argumentsHash,
        string? result, CancellationToken cancellationToken)
    {
        RecordCount++;
        _seen[Key(workflowExecutionId, capabilityName, argumentsHash)] = result;
        return Task.FromResult(true);
    }

    private static string Key(Guid run, string capability, string hash) => $"{run}|{capability}|{hash}";
}

internal sealed class RecordingTraceSink : IExecutionTraceSink
{
    public RecordingTraceSink(bool enabled) => Enabled = enabled;

    public bool Enabled { get; }

    public List<TraceStep> Steps { get; } = [];

    public Task WriteAsync(TraceStep step, CancellationToken cancellationToken)
    {
        Steps.Add(step);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<UniversalAIWorkbench.Domain.Entities.ExecutionTraceEntry>> ReadAsync(
        string correlationId, string tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<UniversalAIWorkbench.Domain.Entities.ExecutionTraceEntry>>([]);
}

internal sealed class StubCapability : ICapability
{
    private readonly object _payload;

    public StubCapability(RiskLevel risk, string permission, object? payload = null)
    {
        _payload = payload ?? new { ok = true };

        Descriptor = new CapabilityDescriptor
        {
            Name = "stub_capability",
            Description = "Stub.",
            InputSchema = JsonSerializer.Deserialize<JsonElement>("{\"type\":\"object\",\"properties\":{}}"),
            Risk = risk,
            RequiredPermission = permission
        };
    }

    public CapabilityDescriptor Descriptor { get; }

    public bool Executed { get; private set; }

    /// <summary>The arguments the handler was actually given, for the approve-with-edits tests.</summary>
    public string ReceivedArguments { get; private set; } = string.Empty;

    /// <summary>How many times the effect actually happened. The number the retry tests are about.</summary>
    public int ExecutionCount { get; private set; }

    public Task<Result<CapabilityOutput>> ExecuteAsync(
        JsonElement arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        Executed = true;
        ExecutionCount++;
        ReceivedArguments = arguments.ToString();
        return Task.FromResult(Result<CapabilityOutput>.Success(new CapabilityOutput(_payload, "done")));
    }
}

internal sealed class SlowCapability : ICapability
{
    private readonly TimeSpan _delay;

    public SlowCapability(TimeSpan delay)
    {
        _delay = delay;

        Descriptor = new CapabilityDescriptor
        {
            Name = "slow_capability",
            Description = "Takes longer than its timeout.",
            InputSchema = JsonSerializer.Deserialize<JsonElement>("{\"type\":\"object\",\"properties\":{}}"),
            Risk = RiskLevel.Read,
            RequiredPermission = Permissions.OrderRead,
            Timeout = TimeSpan.FromMilliseconds(50)
        };
    }

    public CapabilityDescriptor Descriptor { get; }

    public async Task<Result<CapabilityOutput>> ExecuteAsync(
        JsonElement arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        await Task.Delay(_delay, cancellationToken);
        return new CapabilityOutput(new { ok = true }, "done");
    }
}

internal sealed class ValidatingArguments
{
    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.StringLength(64, MinimumLength = 3)]
    public string OrderCode { get; set; } = string.Empty;
}

internal sealed class ValidatingCapability : Capability<ValidatingArguments>
{
    public bool Executed { get; private set; }

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "validating_capability",
        Description = "Requires a well-formed order code.",
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            "{\"type\":\"object\",\"properties\":{\"orderCode\":{\"type\":\"string\"}},\"required\":[\"orderCode\"]}"),
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.OrderRead
    };

    protected override Task<Result<CapabilityOutput>> HandleAsync(
        ValidatingArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        Executed = true;
        return Task.FromResult(Result<CapabilityOutput>.Success(new CapabilityOutput(new { ok = true }, "done")));
    }
}

/// <summary>A store with nothing configured, which is the default state of a fresh deployment.</summary>
/// <summary>A store holding one capability's rules, for the rule-path tests.</summary>
file sealed class FixedPolicyStore : ICapabilityPolicyStore
{
    private readonly IReadOnlyDictionary<string, CapabilityPolicy> _policies;

    public FixedPolicyStore(string capabilityName, IReadOnlyList<PolicyRule> rules) =>
        _policies = new Dictionary<string, CapabilityPolicy>(StringComparer.Ordinal)
        {
            [capabilityName] = new(capabilityName, Enabled: true, AllowedRoles: [], Rules: rules)
        };

    public Task<IReadOnlyDictionary<string, CapabilityPolicy>> GetAllAsync(
        string tenantId, CancellationToken cancellationToken) => Task.FromResult(_policies);

    public Task SaveAsync(
        string tenantId, CapabilityPolicy policy, string updatedBy, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

file sealed class EmptyPolicyStore : ICapabilityPolicyStore
{
    public Task<IReadOnlyDictionary<string, CapabilityPolicy>> GetAllAsync(
        string tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, CapabilityPolicy>>(
            new Dictionary<string, CapabilityPolicy>());

    public Task SaveAsync(
        string tenantId, CapabilityPolicy policy, string updatedBy, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
