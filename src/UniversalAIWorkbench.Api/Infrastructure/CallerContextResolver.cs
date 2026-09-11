using System.Security.Claims;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Builds the <see cref="CallerContext"/> that every downstream authorization decision is made
/// against.
///
/// The critical invariant: tenant, user and permissions come from the authenticated principal
/// only. They are never read from a request body, a query string, or anything the model produced.
/// A client that sends its own tenant id is ignored, because honouring it would make cross-tenant
/// access a single header away.
///
/// Phase 11 replaces the development fallback with Entra ID claims; the contract above does not
/// change, only where the claims originate.
/// </summary>
public static class CallerContextResolver
{
    public const string TenantClaim = "tenant_id";
    public const string PermissionClaim = "permission";

    public static CallerContext Resolve(HttpContext context, IHostEnvironment environment)
    {
        var principal = context.User;
        var correlationId = context.GetCorrelationId();

        if (principal.Identity?.IsAuthenticated == true)
        {
            return FromPrincipal(principal, correlationId);
        }

        if (!environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "Anonymous access reached a caller-context boundary outside Development.");
        }

        return DevelopmentCaller(correlationId);
    }

    private static CallerContext FromPrincipal(ClaimsPrincipal principal, string correlationId)
    {
        var tenantId = principal.FindFirstValue(TenantClaim)
            ?? throw new InvalidOperationException("The authenticated principal carries no tenant claim.");

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("The authenticated principal carries no subject claim.");

        return new CallerContext
        {
            TenantId = tenantId,
            UserId = userId,
            CorrelationId = correlationId,
            Roles = principal.FindAll(ClaimTypes.Role).Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal),
            Permissions = principal.FindAll(PermissionClaim).Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal)
        };
    }

    /// <summary>
    /// Development-only identity so the workbench is usable before Phase 11 wires real identity.
    /// It is unreachable outside Development by construction, not by configuration, so it cannot
    /// be enabled in production by an environment variable.
    /// </summary>
    private static CallerContext DevelopmentCaller(string correlationId) => new()
    {
        TenantId = "acme",
        UserId = "dev-user",
        CorrelationId = correlationId,
        Roles = new HashSet<string>(StringComparer.Ordinal) { Roles.Analyst },
        Permissions = new HashSet<string>(StringComparer.Ordinal)
        {
            Permissions.WorkflowExecute,
            Permissions.CustomerRead,
            Permissions.OrderRead,
            Permissions.IncidentRead,
            Permissions.DocumentRead,
            Permissions.DocumentWrite,
            Permissions.KnowledgeRead,
            // Write and elevated grants are included so the approval flow is demonstrable locally.
            // They are separate permissions on purpose: holding order.write alone is not enough to
            // perform a high-risk write, and highrisk.execute is also what gates deciding an
            // approval - someone who could not perform an action must not be able to authorise it.
            Permissions.OrderWrite,
            Permissions.HighRiskExecute
        }
    };
}
