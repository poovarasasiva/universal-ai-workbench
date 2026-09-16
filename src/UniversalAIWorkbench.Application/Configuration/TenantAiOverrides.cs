using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace UniversalAIWorkbench.Application.Configuration;

/// <summary>
/// One tenant's model choices, overriding the deployment's.
/// </summary>
/// <remarks>
/// Models only, not providers or credentials. A per-tenant provider would mean per-tenant
/// endpoints and per-tenant API keys in the same configuration file, and the first mistake in that
/// file sends one customer's prompts to another customer's account. Choosing a different model on
/// the deployment's own provider covers what a hosted organisation actually asks for - "we want
/// the larger model" - without putting anybody's credentials next to anybody else's.
/// </remarks>
public sealed class TenantAiOverride
{
    public string? Chat { get; set; }
    public string? Fast { get; set; }
    public string? Reasoning { get; set; }
    public string? Vision { get; set; }

    public string? Resolve(ModelRole role) => role switch
    {
        ModelRole.Chat => Chat,
        ModelRole.Fast => Fast,
        ModelRole.Reasoning => Reasoning,
        ModelRole.Vision => Vision,
        _ => null
    };
}

/// <summary>
/// Per-tenant AI settings, bound from <c>Tenants:{id}:AI</c>.
/// </summary>
public sealed class TenantAiOptions
{
    public const string SectionName = "Tenants";

    public IDictionary<string, TenantSection> Tenants { get; set; } =
        new Dictionary<string, TenantSection>(StringComparer.OrdinalIgnoreCase);
}

public sealed class TenantSection
{
    public TenantAiOverride Ai { get; set; } = new();
}

/// <summary>
/// The model a tenant has been given for a role, if any.
/// </summary>
public interface ITenantAiOverrides
{
    /// <summary>The override, or null when this tenant has none and the default applies.</summary>
    string? Resolve(string? tenantId, ModelRole role);
}

public sealed class TenantAiOverrides : ITenantAiOverrides
{
    private readonly IOptionsMonitor<TenantAiOptions> _options;
    private readonly ILogger<TenantAiOverrides> _logger;

    public TenantAiOverrides(
        IOptionsMonitor<TenantAiOptions> options, ILogger<TenantAiOverrides> logger)
    {
        _options = options;
        _logger = logger;
    }

    public string? Resolve(string? tenantId, ModelRole role)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            // No tenant means a background job or a migration, and those get the deployment's
            // default. Guessing a tenant here would give one of them somebody else's model.
            return null;
        }

        if (!_options.CurrentValue.Tenants.TryGetValue(tenantId, out var section))
        {
            return null;
        }

        var model = section.Ai.Resolve(role);

        if (!string.IsNullOrWhiteSpace(model))
        {
            _logger.LogDebug(
                "Tenant {TenantId} uses {Model} for {Role}.", tenantId, model, role);

            return model;
        }

        return null;
    }
}
