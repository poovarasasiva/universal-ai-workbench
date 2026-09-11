using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Api.Endpoints;

public sealed record DevelopmentTokenRequest
{
    [Required]
    [StringLength(64, MinimumLength = 1)]
    public string TenantId { get; init; } = "acme";

    [Required]
    [StringLength(128, MinimumLength = 1)]
    public string UserId { get; init; } = "dev-user";

    /// <summary>Roles to mint. Permissions are derived from the configured role mapping.</summary>
    public IReadOnlyList<string> Roles { get; init; } = [UniversalAIWorkbench.Domain.Security.Roles.Analyst];
}

/// <summary>
/// Issues locally-signed tokens for development and testing.
///
/// This exists so local development uses the real authentication pipeline rather than a bypass.
/// The benefit is not convenience - it is that issuing a token for a different tenant, or for a
/// weaker role, becomes a one-line way to test isolation and RBAC against the actual middleware
/// instead of against a mock.
///
/// It is registered only when the host environment is Development, so it is unreachable in any
/// other deployment by construction rather than by configuration. A flag could be set wrongly; an
/// endpoint that was never mapped cannot be called.
/// </summary>
public static class DevelopmentTokenEndpoints
{
    public static IEndpointRouteBuilder MapDevelopmentTokenEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/dev/token", IssueAsync)
            .WithTags("Development")
            .WithName("IssueDevelopmentToken")
            .WithSummary("Issues a locally-signed token. Development only.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    private static IResult IssueAsync(
        [FromBody] DevelopmentTokenRequest request,
        IOptions<WorkbenchIdentityOptions> identityOptions,
        IHostEnvironment environment,
        ILoggerFactory loggerFactory)
    {
        if (!environment.IsDevelopment())
        {
            // Belt as well as braces. The endpoint is not mapped outside Development, so this is
            // unreachable - but a guard that costs nothing is worth having on a token minter.
            return TypedResults.NotFound();
        }

        var options = identityOptions.Value;

        if (options.Mode != IdentityMode.LocalDevelopment)
        {
            return TypedResults.BadRequest(new
            {
                title = "Local token issuing is disabled",
                detail = "Identity:Mode is not LocalDevelopment; obtain a token from the configured issuer.",
                code = "identity.local_issuing_disabled"
            });
        }

        var local = options.LocalDevelopment;

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, request.UserId),
            new(ClaimTypes.NameIdentifier, request.UserId),
            new(CallerContextResolver.TenantClaim, request.TenantId),
            new(JwtRegisteredClaimNames.Jti, Guid.CreateVersion7().ToString())
        };

        claims.AddRange(request.Roles.Select(role => new Claim(ClaimTypes.Role, role)));

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(local.SigningKey)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: local.Issuer,
            audience: local.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.AddMinutes(local.TokenLifetimeMinutes),
            signingCredentials: credentials);

        var encoded = new JwtSecurityTokenHandler().WriteToken(token);

        loggerFactory.CreateLogger("DevelopmentToken").LogInformation(
            "Issued a development token for {UserId}@{TenantId} with roles {Roles}.",
            request.UserId, request.TenantId, string.Join(", ", request.Roles));

        // Permissions are reported back so it is obvious what the token actually grants - a role
        // name alone does not tell you that.
        var permissions = request.Roles
            .SelectMany(role => options.RolePermissions.TryGetValue(role, out var granted)
                ? granted
                : [])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        return TypedResults.Ok(new
        {
            accessToken = encoded,
            tokenType = "Bearer",
            expiresInSeconds = local.TokenLifetimeMinutes * 60,
            tenantId = request.TenantId,
            userId = request.UserId,
            roles = request.Roles,
            permissions
        });
    }
}
