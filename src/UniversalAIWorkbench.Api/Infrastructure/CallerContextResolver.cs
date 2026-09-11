using System.Security.Claims;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Builds the <see cref="CallerContext"/> that every downstream authorization decision is made
/// against.
///
/// The critical invariant: tenant, user and permissions come from the authenticated principal and
/// from nowhere else. They are never read from a request body, a query string, a header, or
/// anything the model produced. A client that sends its own tenant id is ignored, because
/// honouring it would put cross-tenant access one header away.
///
/// There is no development bypass. An earlier version returned a hard-coded identity for
/// unauthenticated requests in Development, which meant local runs exercised a different code path
/// from production - so a defect in claims handling or policy evaluation could not surface until
/// deployment. Local development now authenticates with a real, locally-signed token instead.
/// </summary>
public static class CallerContextResolver
{
    public const string TenantClaim = "tenant_id";
    public const string PermissionClaim = "permission";

    /// <summary>
    /// Resolves the caller, or throws if the request is not authenticated.
    ///
    /// Throwing rather than returning an anonymous context is deliberate: every caller of this
    /// method is about to make an authorization decision, and there is no safe default identity to
    /// make it against. The authorization middleware rejects unauthenticated requests before they
    /// reach an endpoint, so arriving here without a principal is a wiring bug worth surfacing
    /// loudly rather than papering over.
    /// </summary>
    public static CallerContext Resolve(HttpContext context)
    {
        var principal = context.User;

        if (principal.Identity?.IsAuthenticated != true)
        {
            throw new InvalidOperationException(
                "An unauthenticated request reached a caller-context boundary. "
                + "The endpoint is missing an authorization requirement.");
        }

        var tenantId = principal.FindFirstValue(TenantClaim);

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            // A token with no tenant cannot be scoped to any data. Failing is the only safe
            // outcome: there is no sensible default tenant, and choosing one would be a
            // cross-tenant read waiting to happen.
            throw new InvalidOperationException("The authenticated principal carries no tenant claim.");
        }

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? principal.FindFirstValue("sub")
            ?? throw new InvalidOperationException("The authenticated principal carries no subject claim.");

        return new CallerContext
        {
            TenantId = tenantId,
            UserId = userId,
            CorrelationId = context.GetCorrelationId(),
            Roles = principal.FindAll(ClaimTypes.Role)
                .Select(claim => claim.Value)
                .ToHashSet(StringComparer.Ordinal),
            Permissions = principal.FindAll(PermissionClaim)
                .Select(claim => claim.Value)
                .ToHashSet(StringComparer.Ordinal)
        };
    }

    /// <summary>
    /// Overload kept for call sites that already hold the environment. The environment no longer
    /// affects the result - identity is identity in every environment - so it is ignored.
    /// </summary>
    public static CallerContext Resolve(HttpContext context, IHostEnvironment environment) =>
        Resolve(context);
}
