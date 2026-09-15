using System.ComponentModel.DataAnnotations;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Configuration;

public enum IdentityMode
{
    /// <summary>
    /// Tokens are issued and validated locally with a development signing key. The authentication
    /// pipeline, claims handling and authorization policies are the real ones - only the issuer is
    /// local. Refused outside the Development environment.
    /// </summary>
    LocalDevelopment = 0,

    /// <summary>Bearer tokens from an external issuer, such as Microsoft Entra ID.</summary>
    JwtBearer = 1
}

/// <summary>
/// Identity configuration.
///
/// Local development uses a real JWT pipeline with a local issuer rather than a hard-coded
/// identity object. That costs a little setup and buys a great deal: the same authentication
/// middleware, the same claims parsing and the same authorization policies run locally as in
/// production, so a bug in any of them surfaces during development instead of at deployment. It
/// also makes cross-tenant and insufficient-permission cases testable, because a token can simply
/// be issued for another tenant or a weaker role.
/// </summary>
public sealed class WorkbenchIdentityOptions
{
    public const string SectionName = "Identity";

    public IdentityMode Mode { get; set; } = IdentityMode.LocalDevelopment;

    /// <summary>Token issuer. For Entra ID, https://login.microsoftonline.com/{tenant}/v2.0.</summary>
    public string? Authority { get; set; }

    /// <summary>Expected audience. A token minted for another API must not be accepted here.</summary>
    public string? Audience { get; set; }

    /// <summary>Claim carrying the tenant. Defaults to the platform claim; Entra deployments often use tid.</summary>
    [Required]
    public string TenantClaim { get; set; } = "tenant_id";

    /// <summary>
    /// Maps roles carried in a token to the fine-grained permissions the platform authorizes
    /// against.
    ///
    /// The indirection is deliberate. An identity provider issues coarse roles or group
    /// memberships; the platform authorizes on specific capabilities. Mapping at the boundary lets
    /// permissions be added or tightened without re-issuing tokens or changing the directory, and
    /// keeps the directory free of application detail it has no business knowing.
    /// </summary>
    public IDictionary<string, IList<string>> RolePermissions { get; set; } =
        new Dictionary<string, IList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [Roles.Viewer] = [Permissions.CustomerRead, Permissions.OrderRead],

            [Roles.User] =
            [
                Permissions.WorkflowExecute,
                Permissions.CustomerRead,
                Permissions.OrderRead,
                Permissions.KnowledgeRead
            ],

            [Roles.Support] =
            [
                Permissions.WorkflowExecute,
                Permissions.CustomerRead,
                Permissions.OrderRead,
                Permissions.IncidentRead,
                Permissions.KnowledgeRead,
                Permissions.DocumentRead
            ],

            [Roles.Analyst] =
            [
                Permissions.WorkflowExecute,
                Permissions.CustomerRead,
                Permissions.OrderRead,
                Permissions.IncidentRead,
                Permissions.IncidentWrite,
                Permissions.KnowledgeRead,
                Permissions.DocumentRead,
                Permissions.DocumentWrite,
                // Analysts may request a write, but performing a high-risk one still needs
                // highrisk.execute, which this role deliberately does not grant.
                Permissions.OrderWrite,
                // Research is the role's actual job. Support and User do not get it: it spends
                // money on every search, and it points this deployment's network position at
                // destinations chosen from a model's reading.
                Permissions.ResearchExecute
            ],

            [Roles.Admin] =
            [
                Permissions.WorkflowExecute,
                Permissions.CustomerRead,
                Permissions.CustomerWrite,
                Permissions.OrderRead,
                Permissions.OrderWrite,
                Permissions.IncidentRead,
                Permissions.IncidentWrite,
                Permissions.KnowledgeRead,
                Permissions.DocumentRead,
                Permissions.DocumentWrite,
                Permissions.ResearchExecute,
                Permissions.HighRiskExecute,

                // Admin only. Running model-written code is a narrower grant than "may change
                // things": an Analyst who may request a cancellation has no need of it.
                Permissions.CodeExecute,

                // Granted to Admin only for now. Memory is off by default anyway, and a deployment
                // that turns it on should decide who gets it rather than inherit a default.
                Permissions.MemoryWrite,

                Permissions.AdminManage
            ]
        };

    public LocalDevelopmentIdentityOptions LocalDevelopment { get; set; } = new();
}

/// <summary>
/// Settings for the local token issuer. Only read when <see cref="IdentityMode.LocalDevelopment"/>
/// is active, which is itself refused outside the Development environment.
/// </summary>
public sealed class LocalDevelopmentIdentityOptions
{
    /// <summary>
    /// Symmetric signing key for locally issued tokens.
    ///
    /// A fixed development value is acceptable precisely because it is worthless: the mode that
    /// uses it cannot start outside Development, so a leaked key signs tokens no real deployment
    /// will accept.
    /// </summary>
    [Required]
    [MinLength(32)]
    public string SigningKey { get; set; } = "development-only-signing-key-not-a-secret-32+chars";

    public string Issuer { get; set; } = "universal-ai-workbench-dev";

    public string Audience { get; set; } = "universal-ai-workbench";

    [Range(1, 1440)]
    public int TokenLifetimeMinutes { get; set; } = 60;
}
