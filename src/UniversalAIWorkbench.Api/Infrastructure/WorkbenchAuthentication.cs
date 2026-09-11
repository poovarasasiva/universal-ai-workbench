using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Authentication and authorization wiring.
///
/// One pipeline for both modes. Local development differs only in who signs the token, so the
/// claims parsing, the tenant binding and every authorization policy are the same code locally as
/// in production - which is the only way a bug in them shows up before deployment.
/// </summary>
public static class WorkbenchAuthentication
{
    public static IServiceCollection AddWorkbenchIdentity(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOptions<WorkbenchIdentityOptions>()
            .Bind(configuration.GetSection(WorkbenchIdentityOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();

        var options = configuration.GetSection(WorkbenchIdentityOptions.SectionName)
            .Get<WorkbenchIdentityOptions>() ?? new WorkbenchIdentityOptions();

        if (options.Mode == IdentityMode.LocalDevelopment && !environment.IsDevelopment())
        {
            // Refused at startup rather than at request time. A misconfigured deployment should
            // fail to start, loudly, rather than come up quietly accepting locally-signed tokens.
            throw new InvalidOperationException(
                "Identity:Mode is LocalDevelopment, which is only permitted in the Development "
                + "environment. Configure JwtBearer with a real Authority for this deployment.");
        }

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(jwt => Configure(jwt, options, environment));

        services.AddAuthorization(authorization =>
        {
            // Every permission becomes a policy, so an endpoint states the permission it needs
            // rather than re-deriving it from roles. Adding a permission does not require touching
            // any endpoint that does not use it.
            foreach (var permission in AllPermissions())
            {
                authorization.AddPolicy(permission, policy => policy
                    .RequireAuthenticatedUser()
                    .RequireClaim(CallerContextResolver.PermissionClaim, permission));
            }

            // Anything not explicitly anonymous requires an authenticated caller. Defaulting to
            // open and remembering to close each endpoint is how one gets left open.
            authorization.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });

        return services;
    }

    private static void Configure(
        JwtBearerOptions jwt, WorkbenchIdentityOptions options, IHostEnvironment environment)
    {
        jwt.MapInboundClaims = false;

        if (options.Mode == IdentityMode.JwtBearer)
        {
            jwt.Authority = options.Authority
                ?? throw new InvalidOperationException("Identity:Authority must be configured for JwtBearer.");

            jwt.Audience = options.Audience;

            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                // Tight rather than the five-minute default: a long skew extends the window in
                // which a revoked or expired token still works.
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = ClaimTypes.NameIdentifier,
                RoleClaimType = ClaimTypes.Role
            };
        }
        else
        {
            var local = options.LocalDevelopment;

            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = local.Issuer,
                ValidateAudience = true,
                ValidAudience = local.Audience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(local.SigningKey)),
                ClockSkew = TimeSpan.FromSeconds(30),
                NameClaimType = ClaimTypes.NameIdentifier,
                RoleClaimType = ClaimTypes.Role
            };

            // HTTPS metadata is irrelevant with a local symmetric key and no discovery endpoint.
            jwt.RequireHttpsMetadata = false;
        }

        jwt.Events = new JwtBearerEvents
        {
            OnTokenValidated = context => ExpandPermissionsAsync(context, options),

            OnChallenge = context =>
            {
                // The default challenge leaks validation detail in a WWW-Authenticate header,
                // which tells an attacker exactly why a token was rejected.
                context.Response.Headers.Remove("WWW-Authenticate");
                return Task.CompletedTask;
            }
        };
    }

    /// <summary>
    /// Turns the roles in a validated token into the permission claims the platform authorizes on.
    ///
    /// Done once here, at the boundary, rather than at each authorization check. That keeps the
    /// mapping in one place and means a permission check is a simple claim test with no role logic
    /// scattered through the application.
    ///
    /// Permissions present directly in the token are honoured too, so an identity provider capable
    /// of issuing fine-grained claims can bypass the role mapping entirely.
    /// </summary>
    private static Task ExpandPermissionsAsync(TokenValidatedContext context, WorkbenchIdentityOptions options)
    {
        if (context.Principal?.Identity is not ClaimsIdentity identity)
        {
            return Task.CompletedTask;
        }

        var granted = new HashSet<string>(StringComparer.Ordinal);

        foreach (var role in identity.FindAll(ClaimTypes.Role).Select(claim => claim.Value))
        {
            if (options.RolePermissions.TryGetValue(role, out var permissions))
            {
                foreach (var permission in permissions)
                {
                    granted.Add(permission);
                }
            }
        }

        var existing = identity.FindAll(CallerContextResolver.PermissionClaim)
            .Select(claim => claim.Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var permission in granted.Except(existing))
        {
            identity.AddClaim(new Claim(CallerContextResolver.PermissionClaim, permission));
        }

        // The tenant claim may arrive under a provider-specific name. Normalising it here means
        // nothing downstream has to know which provider issued the token.
        if (!string.Equals(options.TenantClaim, CallerContextResolver.TenantClaim, StringComparison.Ordinal)
            && identity.FindFirst(options.TenantClaim) is { } tenantClaim
            && identity.FindFirst(CallerContextResolver.TenantClaim) is null)
        {
            identity.AddClaim(new Claim(CallerContextResolver.TenantClaim, tenantClaim.Value));
        }

        return Task.CompletedTask;
    }

    private static IEnumerable<string> AllPermissions() =>
    [
        Permissions.WorkflowExecute,
        Permissions.DocumentRead,
        Permissions.DocumentWrite,
        Permissions.IncidentRead,
        Permissions.IncidentWrite,
        Permissions.CustomerRead,
        Permissions.CustomerWrite,
        Permissions.OrderRead,
        Permissions.OrderWrite,
        Permissions.KnowledgeRead,
        Permissions.HighRiskExecute,
        Permissions.AdminManage
    ];
}
