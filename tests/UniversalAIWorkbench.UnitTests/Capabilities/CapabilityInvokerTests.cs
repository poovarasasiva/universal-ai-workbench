using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Capabilities;

public class CapabilityInvokerTests
{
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
        // has NOT run. The effect must not have happened by the time the user is asked.
        var audit = new RecordingAuditSink();
        var capability = new StubCapability(RiskLevel.HighRiskWrite, Permissions.OrderWrite);
        var invoker = Create(capability, audit);

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            Arguments(),
            Caller,
            new CapabilityInvocationContext(Rationale: "The user asked me to."),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequiresApproval.Should().BeTrue();
        result.Value.Approval!.Risk.Should().Be(RiskLevel.HighRiskWrite);
        result.Value.Output.Should().BeNull();
        capability.Executed.Should().BeFalse();
        audit.Entries.Should().ContainSingle(entry => entry.Result == "approval_required");
    }

    [Fact]
    public async Task Executes_WhenApprovalHasBeenGranted()
    {
        var capability = new StubCapability(RiskLevel.HighRiskWrite, Permissions.OrderWrite);
        var invoker = Create(capability, new RecordingAuditSink());

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name,
            Arguments(),
            Caller,
            new CapabilityInvocationContext(ApprovalGranted: true),
            CancellationToken.None);

        result.Value.RequiresApproval.Should().BeFalse();
        capability.Executed.Should().BeTrue();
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

        var badArguments = JsonSerializer.Deserialize<JsonElement>("""{"orderCode":""}""");

        var result = await invoker.InvokeAsync(
            capability.Descriptor.Name, badArguments, Caller, new CapabilityInvocationContext(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(ErrorKind.Validation);
        capability.Executed.Should().BeFalse();
    }

    private static JsonElement Arguments() => JsonSerializer.Deserialize<JsonElement>("{}");

    private static CapabilityInvoker Create(
        ICapability capability, IAuditSink audit, int maxToolResultBytes = 32_768) =>
        new(new CapabilityRegistry([capability]),
            new CapabilityAuthorizer(new StaticOptionsMonitor<SecurityOptions>(new SecurityOptions())),
            audit,
            new StaticOptionsMonitor<WorkflowOptions>(new WorkflowOptions { MaxToolResultBytes = maxToolResultBytes }),
            NullLogger<CapabilityInvoker>.Instance);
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
            InputSchema = JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{}}"""),
            Risk = risk,
            RequiredPermission = permission
        };
    }

    public CapabilityDescriptor Descriptor { get; }

    public bool Executed { get; private set; }

    public Task<Result<CapabilityOutput>> ExecuteAsync(
        JsonElement arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        Executed = true;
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
            InputSchema = JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{}}"""),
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
            """{"type":"object","properties":{"orderCode":{"type":"string"}},"required":["orderCode"]}"""),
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
