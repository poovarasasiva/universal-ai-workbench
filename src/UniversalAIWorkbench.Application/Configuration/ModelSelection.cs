using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Configuration;

/// <summary>
/// What a call needs from a model.
/// </summary>
/// <param name="ToolCalling">The call will offer tools. A model without them silently does nothing.</param>
/// <param name="StructuredOutput">The call constrains decoding to a schema.</param>
/// <param name="Vision">The call includes an image.</param>
/// <param name="MinimumContextTokens">
/// How much context the call needs. A model with a smaller window does not fail - it truncates,
/// which is worse, because the answer looks complete and is missing the middle.
/// </param>
public sealed record ModelRequirements(
    bool ToolCalling = false,
    bool StructuredOutput = false,
    bool Vision = false,
    int? MinimumContextTokens = null)
{
    public static readonly ModelRequirements None = new();
}

/// <summary>
/// Which models may serve a role, in preference order.
/// </summary>
public sealed class ModelSelectionOptions
{
    public const string SectionName = "ModelSelection";

    /// <summary>
    /// Candidates per role, best first. A role with no entry falls back to the single model
    /// configured under AI:Models, which is what every existing deployment has.
    /// </summary>
    public IDictionary<string, IList<string>> Candidates { get; set; } =
        new Dictionary<string, IList<string>>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Chooses the model for a call from what it needs.
///
/// **Configured, never learned.** A policy that adapted from observed latency or cost would make
/// which model handled a request depend on traffic it cannot see - so the same call would be
/// answered by different models on Tuesday, and the difference would be invisible in every log.
/// An operator who lists candidates gets a decision they can predict and reproduce.
///
/// The property that matters: <b>a call needing tool calling never gets a model known not to have
/// it.</b> That failure is silent in the worst way - the model does not error, it simply answers
/// from its own head while the tools sit unused, and the answer looks like every other answer.
/// Refusing to run is the only honest outcome when nothing suitable is configured.
/// </summary>
public interface IModelSelectionPolicy
{
    /// <summary>
    /// The model to use, or a refusal when no candidate can do what the call needs.
    /// </summary>
    Result<string> Select(ModelRole role, ModelRequirements requirements, string? tenantId = null);
}

public sealed class ModelSelectionPolicy : IModelSelectionPolicy
{
    private readonly IOptionsMonitor<ModelSelectionOptions> _options;
    private readonly IOptionsMonitor<AiOptions> _ai;
    private readonly ITenantAiOverrides _overrides;
    private readonly IModelCapabilityRegistry _capabilities;
    private readonly ILogger<ModelSelectionPolicy> _logger;

    public ModelSelectionPolicy(
        IOptionsMonitor<ModelSelectionOptions> options,
        IOptionsMonitor<AiOptions> ai,
        ITenantAiOverrides overrides,
        IModelCapabilityRegistry capabilities,
        ILogger<ModelSelectionPolicy> logger)
    {
        _options = options;
        _ai = ai;
        _overrides = overrides;
        _capabilities = capabilities;
        _logger = logger;
    }

    public Result<string> Select(ModelRole role, ModelRequirements requirements, string? tenantId = null)
    {
        var candidates = Candidates(role, tenantId);

        if (candidates.Count == 0)
        {
            return Error.Dependency(
                "model.none_configured",
                $"No model is configured for the {role} role.");
        }

        // Known-capable first, in the operator's order. Only then the ones nobody has described.
        //
        // Unknown is not the same as unsuitable: the capability registry starts empty on a fresh
        // deployment, and treating silence as "cannot" would refuse every call until somebody
        // filled in a table they have never heard of. But a model that is known to satisfy the
        // requirement is always the better choice, so unknowns are a second pass rather than a
        // tie-break inside the first.
        foreach (var candidate in candidates)
        {
            if (Satisfies(candidate, requirements, allowUnknown: false))
            {
                return candidate;
            }
        }

        foreach (var candidate in candidates)
        {
            if (Satisfies(candidate, requirements, allowUnknown: true))
            {
                _logger.LogInformation(
                    "Selected {Model} for {Role} without knowing it meets the requirements. "
                    + "Describe it under ModelCapabilities to make this deterministic.",
                    candidate, role);

                return candidate;
            }
        }

        // Nothing suitable. Refusing beats running: a model without tool calling does not fail
        // when handed tools, it answers without them, and nobody finds out.
        _logger.LogError(
            "No model for {Role} meets the requirements ({Requirements}). Candidates: {Candidates}.",
            role, Describe(requirements), string.Join(", ", candidates));

        return Error.Dependency(
            "model.no_suitable_candidate",
            $"No model configured for {role} can do what this request needs ({Describe(requirements)}).");
    }

    /// <summary>
    /// The candidate list for a role: the tenant's, the deployment's, or the single configured
    /// model, in that order of specificity.
    /// </summary>
    private List<string> Candidates(ModelRole role, string? tenantId)
    {
        if (_overrides.Resolve(tenantId, role) is { } tenantModel)
        {
            return [tenantModel];
        }

        if (_options.CurrentValue.Candidates.TryGetValue(role.ToString(), out var configured)
            && configured.Count > 0)
        {
            return configured.Where(model => !string.IsNullOrWhiteSpace(model)).ToList();
        }

        // Every deployment that predates this policy. Resolve throws only for Vision, which is the
        // one role that genuinely may not exist on a profile.
        try
        {
            return [_ai.CurrentValue.Models.Resolve(role)];
        }
        catch (NotSupportedException)
        {
            return [];
        }
    }

    private bool Satisfies(string modelId, ModelRequirements requirements, bool allowUnknown)
    {
        var described = _capabilities.Describe(modelId);

        return Meets(described.ToolCalling, requirements.ToolCalling, allowUnknown)
            && Meets(described.StructuredOutput, requirements.StructuredOutput, allowUnknown)
            && Meets(described.Vision, requirements.Vision, allowUnknown)
            && MeetsContext(described.ContextTokens, requirements.MinimumContextTokens, allowUnknown);
    }

    /// <summary>
    /// Whether a capability satisfies a requirement.
    ///
    /// A requirement nobody asked for is always met. A requirement asked for is met when the model
    /// is known to have it - or, on the second pass, when nobody has said either way. Known-false
    /// never passes, on either pass: that is the whole guarantee.
    /// </summary>
    private static bool Meets(bool? capability, bool required, bool allowUnknown) =>
        !required || capability switch
        {
            true => true,
            false => false,
            null => allowUnknown
        };

    private static bool MeetsContext(int? available, int? required, bool allowUnknown) =>
        required is null || available switch
        {
            null => allowUnknown,
            var known => known >= required
        };

    private static string Describe(ModelRequirements requirements)
    {
        var needs = new List<string>();

        if (requirements.ToolCalling) needs.Add("tool calling");
        if (requirements.StructuredOutput) needs.Add("structured output");
        if (requirements.Vision) needs.Add("vision");
        if (requirements.MinimumContextTokens is { } tokens) needs.Add($"{tokens:N0} tokens of context");

        return needs.Count == 0 ? "no special requirements" : string.Join(", ", needs);
    }
}
