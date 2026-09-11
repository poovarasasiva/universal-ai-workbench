namespace UniversalAIWorkbench.Domain.Security;

/// <summary>
/// The authenticated caller's security context, resolved once at the API edge from the
/// authenticated identity. TenantId is never read from a client-supplied value.
/// Flows unchanged through workflows, agents and tool execution so every authorization
/// decision is made against the original caller, not against whatever the model asked for.
/// </summary>
public sealed record CallerContext
{
    public required string TenantId { get; init; }
    public required string UserId { get; init; }
    public required string CorrelationId { get; init; }
    public IReadOnlySet<string> Roles { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> Permissions { get; init; } = new HashSet<string>();

    public bool Has(string permission) => Permissions.Contains(permission);

    public bool IsInRole(string role) => Roles.Contains(role);
}
