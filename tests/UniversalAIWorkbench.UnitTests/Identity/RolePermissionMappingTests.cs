using FluentAssertions;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Identity;

/// <summary>
/// The role-to-permission map is the deployment's access policy expressed as data. These tests pin
/// the properties that make it safe, so a well-meaning edit that widens a role fails here rather
/// than in production.
/// </summary>
public class RolePermissionMappingTests
{
    [Fact]
    public void OnlyAdminHoldsTheElevatedGrant()
    {
        // highrisk.execute is what permits a destructive action AND what permits approving one.
        // If any other role acquired it, separation of duties would collapse silently.
        var options = new WorkbenchIdentityOptions();

        foreach (var (role, permissions) in options.RolePermissions)
        {
            var holdsElevated = permissions.Contains(Permissions.HighRiskExecute);

            holdsElevated.Should().Be(
                string.Equals(role, Roles.Admin, StringComparison.OrdinalIgnoreCase),
                because: $"'{role}' should only hold highrisk.execute if it is Admin");
        }
    }

    [Fact]
    public void AnalystCanRequestAHighRiskWriteButNotApproveOne()
    {
        // Separation of duties. An analyst holds order.write, so they can ask for a cancellation,
        // but they cannot authorise it - someone else must.
        var analyst = new WorkbenchIdentityOptions().RolePermissions[Roles.Analyst];

        analyst.Should().Contain(Permissions.OrderWrite);
        analyst.Should().NotContain(Permissions.HighRiskExecute);
    }

    [Fact]
    public void ViewerHoldsNoWritePermissionAtAll()
    {
        var viewer = new WorkbenchIdentityOptions().RolePermissions[Roles.Viewer];

        viewer.Should().NotContain(permission => permission.EndsWith(".write", StringComparison.Ordinal));
        viewer.Should().NotContain(Permissions.HighRiskExecute);
        viewer.Should().NotContain(Permissions.AdminManage);
    }

    [Fact]
    public void OnlyAdminCanManageTheDeployment()
    {
        var options = new WorkbenchIdentityOptions();

        options.RolePermissions
            .Where(pair => pair.Value.Contains(Permissions.AdminManage))
            .Select(pair => pair.Key)
            .Should().BeEquivalentTo([Roles.Admin]);
    }

    [Fact]
    public void EachRoleIsAtLeastAsPermissiveAsTheOneBelowIt()
    {
        // The ladder should be monotonic. A role that is nominally higher but silently lacks a
        // permission of a lower one is a confusing policy, and usually an accident.
        var options = new WorkbenchIdentityOptions();

        var ladder = new[] { Roles.Viewer, Roles.User, Roles.Support, Roles.Analyst, Roles.Admin };

        for (var index = 1; index < ladder.Length; index++)
        {
            var lower = options.RolePermissions[ladder[index - 1]];
            var higher = options.RolePermissions[ladder[index]];

            higher.Should().Contain(
                lower,
                because: $"'{ladder[index]}' should include everything '{ladder[index - 1]}' can do");
        }
    }

    [Fact]
    public void EveryGrantedPermissionIsARealOne()
    {
        // A typo in a permission string would grant nothing and fail silently - the check would
        // simply never match. Catching it here makes the failure loud.
        var known = typeof(Permissions)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);

        var granted = new WorkbenchIdentityOptions().RolePermissions
            .SelectMany(pair => pair.Value)
            .Distinct(StringComparer.Ordinal);

        granted.Should().OnlyContain(permission => known.Contains(permission));
    }
}
