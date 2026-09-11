using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Identity;

/// <summary>
/// The caller context is what every authorization decision is made against. If it can be
/// influenced by anything other than the authenticated principal, every control above it is
/// decorative.
/// </summary>
public class CallerContextResolverTests
{
    [Fact]
    public void ReadsTenantUserRolesAndPermissionsFromThePrincipal()
    {
        var context = ContextFor(
            new Claim(CallerContextResolver.TenantClaim, "acme"),
            new Claim(ClaimTypes.NameIdentifier, "alice"),
            new Claim(ClaimTypes.Role, Roles.Analyst),
            new Claim(CallerContextResolver.PermissionClaim, Permissions.OrderRead));

        var caller = CallerContextResolver.Resolve(context);

        caller.TenantId.Should().Be("acme");
        caller.UserId.Should().Be("alice");
        caller.IsInRole(Roles.Analyst).Should().BeTrue();
        caller.Has(Permissions.OrderRead).Should().BeTrue();
        caller.Has(Permissions.HighRiskExecute).Should().BeFalse();
    }

    [Fact]
    public void IgnoresATenantSuppliedByHeader()
    {
        // The decisive test. If a header could influence the tenant, cross-tenant access would be
        // one curl flag away regardless of every other control in the system.
        var context = ContextFor(
            new Claim(CallerContextResolver.TenantClaim, "acme"),
            new Claim(ClaimTypes.NameIdentifier, "alice"));

        context.Request.Headers["X-Tenant-Id"] = "contoso";
        context.Request.Headers["tenant_id"] = "contoso";

        CallerContextResolver.Resolve(context).TenantId.Should().Be("acme");
    }

    [Fact]
    public void ThrowsForAnUnauthenticatedRequest()
    {
        // There is no safe default identity to authorize against, so this fails loudly rather
        // than inventing one. Reaching here unauthenticated is a missing authorization
        // requirement on an endpoint - a wiring bug worth surfacing.
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) };

        var act = () => CallerContextResolver.Resolve(context);

        act.Should().Throw<InvalidOperationException>().WithMessage("*unauthenticated*");
    }

    [Fact]
    public void ThrowsWhenTheTokenCarriesNoTenant()
    {
        // A token with no tenant cannot be scoped to any data. Choosing a default would be a
        // cross-tenant read waiting to happen.
        var context = ContextFor(new Claim(ClaimTypes.NameIdentifier, "alice"));

        var act = () => CallerContextResolver.Resolve(context);

        act.Should().Throw<InvalidOperationException>().WithMessage("*tenant*");
    }

    [Fact]
    public void ThrowsWhenTheTokenCarriesNoSubject()
    {
        var context = ContextFor(new Claim(CallerContextResolver.TenantClaim, "acme"));

        var act = () => CallerContextResolver.Resolve(context);

        act.Should().Throw<InvalidOperationException>().WithMessage("*subject*");
    }

    [Fact]
    public void AcceptsSubAsAnAlternativeSubjectClaim()
    {
        // Providers differ on which claim carries the subject; both spellings are honoured so a
        // provider change does not become a code change.
        var context = ContextFor(
            new Claim(CallerContextResolver.TenantClaim, "acme"),
            new Claim("sub", "alice"));

        CallerContextResolver.Resolve(context).UserId.Should().Be("alice");
    }

    [Fact]
    public void GrantsNoPermissionsWhenTheTokenCarriesNone()
    {
        // Failing closed: a token with roles the deployment does not recognise grants nothing,
        // rather than falling back to some baseline set.
        var context = ContextFor(
            new Claim(CallerContextResolver.TenantClaim, "acme"),
            new Claim(ClaimTypes.NameIdentifier, "alice"),
            new Claim(ClaimTypes.Role, "SomeUnknownRole"));

        var caller = CallerContextResolver.Resolve(context);

        caller.Permissions.Should().BeEmpty();
    }

    private static DefaultHttpContext ContextFor(params Claim[] claims) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test"))
    };
}
