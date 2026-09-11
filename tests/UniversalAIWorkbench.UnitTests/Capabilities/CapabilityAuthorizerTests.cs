using System.Text.Json;
using FluentAssertions;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Capabilities;

/// <summary>
/// These tests encode the security contract of the platform. If one of them fails, the failure is
/// that an action the application should have refused would now be permitted.
/// </summary>
public class CapabilityAuthorizerTests
{
    private static readonly JsonElement EmptySchema =
        JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{}}""");

    [Fact]
    public void Allows_ReadCapability_WhenCallerHoldsThePermission()
    {
        var authorizer = Create();
        var caller = CallerWith(Permissions.OrderRead);

        var result = authorizer.Authorize(Descriptor(RiskLevel.Read, Permissions.OrderRead), caller);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(AuthorizationOutcome.Allowed);
    }

    [Fact]
    public void Denies_WhenCallerLacksThePermission()
    {
        var authorizer = Create();
        var caller = CallerWith(Permissions.CustomerRead);

        var result = authorizer.Authorize(Descriptor(RiskLevel.Read, Permissions.OrderRead), caller);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(ErrorKind.Forbidden);
        result.Error.Code.Should().Be("capability.not_authorized");
    }

    [Fact]
    public void Denies_HighRiskWrite_WhenCallerHasTheDomainPermissionButNoElevatedGrant()
    {
        // Holding "order.write" must not be enough to perform a high-risk write. Elevation is a
        // separate, explicit grant, so a broadly-permissioned support user cannot be talked into
        // a damaging action by a persuasive prompt.
        var authorizer = Create();
        var caller = CallerWith(Permissions.OrderWrite);

        var result = authorizer.Authorize(Descriptor(RiskLevel.HighRiskWrite, Permissions.OrderWrite), caller);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("capability.high_risk_not_authorized");
    }

    [Fact]
    public void RequiresApproval_ForHighRiskWrite_EvenWhenFullyPermitted()
    {
        var authorizer = Create();
        var caller = CallerWith(Permissions.OrderWrite, Permissions.HighRiskExecute);

        var result = authorizer.Authorize(Descriptor(RiskLevel.HighRiskWrite, Permissions.OrderWrite), caller);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(AuthorizationOutcome.ApprovalRequired);
    }

    [Fact]
    public void RequiresApproval_ForCriticalCapability()
    {
        var authorizer = Create();
        var caller = CallerWith(Permissions.DocumentWrite, Permissions.HighRiskExecute);

        var result = authorizer.Authorize(Descriptor(RiskLevel.Critical, Permissions.DocumentWrite), caller);

        result.Value.Should().Be(AuthorizationOutcome.ApprovalRequired);
    }

    [Fact]
    public void Denies_WhenCapabilityIsOutsideTheWorkflowAllowList()
    {
        // A workflow may only use what it declared. Otherwise a model that knows a tool exists
        // could reach for it from a workflow that was never reviewed for that capability.
        var authorizer = Create();
        var caller = CallerWith(Permissions.OrderRead);
        var allowed = new HashSet<string> { "get_customer" };

        var result = authorizer.Authorize(
            Descriptor(RiskLevel.Read, Permissions.OrderRead), caller, allowed);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("capability.not_in_workflow");
    }

    [Fact]
    public void Denies_WhenCapabilityIsNotEnabledInTheDeployment()
    {
        var authorizer = Create(new SecurityOptions { AllowedCapabilities = { "some_other_tool" } });
        var caller = CallerWith(Permissions.OrderRead);

        var result = authorizer.Authorize(Descriptor(RiskLevel.Read, Permissions.OrderRead), caller);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("capability.not_enabled");
    }

    [Fact]
    public void DeploymentAllowList_IsCheckedBeforePermission()
    {
        // Ordering matters: a disabled capability must report as disabled regardless of who asks,
        // so that probing with a privileged account cannot reveal the permission model.
        var authorizer = Create(new SecurityOptions { AllowedCapabilities = { "only_this" } });
        var caller = CallerWith(); // holds nothing at all

        var result = authorizer.Authorize(Descriptor(RiskLevel.Read, Permissions.OrderRead), caller);

        result.Error!.Code.Should().Be("capability.not_enabled");
    }

    [Fact]
    public void ApprovalGate_CanBeDisabledByConfiguration_ButPermissionChecksStillApply()
    {
        var authorizer = Create(new SecurityOptions { RequireApprovalForHighRisk = false });
        var permitted = CallerWith(Permissions.OrderWrite, Permissions.HighRiskExecute);
        var unprivileged = CallerWith(Permissions.OrderWrite);

        var descriptor = Descriptor(RiskLevel.HighRiskWrite, Permissions.OrderWrite);

        authorizer.Authorize(descriptor, permitted).Value.Should().Be(AuthorizationOutcome.Allowed);
        authorizer.Authorize(descriptor, unprivileged).IsSuccess.Should().BeFalse();
    }

    private static CapabilityAuthorizer Create(SecurityOptions? options = null) =>
        new(new StaticOptionsMonitor<SecurityOptions>(options ?? new SecurityOptions()));

    private static CallerContext CallerWith(params string[] permissions) => new()
    {
        TenantId = "acme",
        UserId = "user-1",
        CorrelationId = "corr-1",
        Permissions = permissions.ToHashSet(StringComparer.Ordinal)
    };

    private static CapabilityDescriptor Descriptor(RiskLevel risk, string permission) => new()
    {
        Name = "test_capability",
        Description = "Test capability.",
        InputSchema = EmptySchema,
        Risk = risk,
        RequiredPermission = permission
    };
}
