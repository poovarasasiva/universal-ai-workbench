using System.Security.Claims;
using UniversalAIWorkbench.Application.Quotas;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Publishes the authenticated tenant to the current asynchronous flow, so the model pipeline can
/// meter against it.
///
/// Must run after authentication, because before it there is no claim to read. It reads the claim
/// directly rather than going through <c>CallerContextResolver</c>: that throws for an
/// unauthenticated request, which is correct where an authorization decision is about to be made
/// and wrong here - anonymous endpoints exist (health, the development token issuer) and must not
/// be turned into 500s by a metering concern.
///
/// This does not authorize anything and must never be mistaken for something that does. It only
/// labels the flow for accounting. Every authorization decision still comes from the explicit
/// <c>CallerContext</c> the endpoint resolves for itself.
/// </summary>
public sealed class AmbientTenantMiddleware
{
    private readonly RequestDelegate _next;

    public AmbientTenantMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var tenantId = context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirstValue(CallerContextResolver.TenantClaim)
            : null;

        var userId = context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirstValue(System.Security.Claims.ClaimTypes.NameIdentifier)
            : null;

        using var ambient = AmbientTenant.Use(tenantId);
        using var ambientUser = AmbientUser.Use(userId);

        await _next(context);
    }
}
