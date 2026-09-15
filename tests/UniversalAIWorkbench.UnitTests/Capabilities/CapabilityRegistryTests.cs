using System.Text.Json;
using FluentAssertions;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Capabilities;

/// <summary>
/// What the platform can do, and where that list comes from.
///
/// The registry used to be built straight from DI, which made the surface immutable at startup -
/// good - but also meant external MCP tools could not be capabilities at all, because connecting to
/// a server is asynchronous and can fail. They were handed to agents as raw functions instead,
/// outside authorization, policy, approval and audit entirely.
///
/// Composing from sources keeps the property that matters: the surface is still decided by
/// configuration an operator wrote, never by a model or a remote party.
/// </summary>
public class CapabilityRegistryTests
{
    [Fact]
    public void CapabilitiesFromSeveralSourcesAreAllResolvable()
    {
        var registry = new CapabilityRegistry(
        [
            new StaticCapabilitySource([Fake("get_order_status")]),
            new StaticCapabilitySource([Fake("mcp_issues_search")])
        ]);

        registry.Resolve("get_order_status").IsSuccess.Should().BeTrue();
        registry.Resolve("mcp_issues_search").IsSuccess.Should().BeTrue();
        registry.Descriptors.Should().HaveCount(2);
    }

    [Fact]
    public void AnUnknownNameIsRefusedRatherThanGuessed()
    {
        var registry = new CapabilityRegistry([new StaticCapabilitySource([Fake("get_order_status")])]);

        var result = registry.Resolve("delete_everything");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("capability.unknown");
    }

    [Fact]
    public void TwoCapabilitiesWithTheSameNameFailLoudly()
    {
        // Ambiguous authorization is the concern: the model asks for a name and the platform must
        // know exactly what runs. Resolving by whichever source was enumerated first would make
        // that depend on registration order.
        var build = () => new CapabilityRegistry(
        [
            new StaticCapabilitySource([Fake("get_order_status")]),
            new StaticCapabilitySource([Fake("get_order_status")])
        ]);

        build.Should().Throw<InvalidOperationException>()
            .WithMessage("*Duplicate capability name*get_order_status*");
    }

    [Fact]
    public void AnEmptySourceContributesNothingRatherThanFailing()
    {
        // The ordinary case: MCP is off, so its source is empty. That must be unremarkable.
        var registry = new CapabilityRegistry(
        [
            new StaticCapabilitySource([Fake("get_order_status")]),
            new StaticCapabilitySource([])
        ]);

        registry.Descriptors.Should().ContainSingle();
    }

    [Fact]
    public void OnlyOptedInCapabilitiesReachTheMcpSurface()
    {
        // Opt-in, not opt-out. A capability added without thinking about external clients must not
        // become reachable by one.
        var registry = new CapabilityRegistry(
        [
            new StaticCapabilitySource(
            [
                Fake("get_order_status", exposeViaMcp: true),
                Fake("cancel_order", exposeViaMcp: false)
            ])
        ]);

        registry.McpExposed.Select(capability => capability.Descriptor.Name)
            .Should().BeEquivalentTo(["get_order_status"]);
    }

    private static ICapability Fake(string name, bool exposeViaMcp = false) =>
        new FakeCapability(name, exposeViaMcp);

    private sealed class FakeCapability : ICapability
    {
        public FakeCapability(string name, bool exposeViaMcp) => Descriptor = new CapabilityDescriptor
        {
            Name = name,
            Description = $"The {name} capability.",
            InputSchema = JsonDocument.Parse("""{"type":"object"}""").RootElement,
            Risk = RiskLevel.Read,
            RequiredPermission = Permissions.OrderRead,
            ExposeViaMcp = exposeViaMcp
        };

        public CapabilityDescriptor Descriptor { get; }

        public Task<Result<CapabilityOutput>> ExecuteAsync(
            JsonElement arguments, CallerContext caller, CancellationToken cancellationToken) =>
            Task.FromResult(Result<CapabilityOutput>.Success(new CapabilityOutput(null, "ok")));
    }
}
