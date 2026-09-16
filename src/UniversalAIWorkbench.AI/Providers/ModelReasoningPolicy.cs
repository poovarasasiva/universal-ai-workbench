using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>
/// Decides the reasoning effort for a call, and says so once when a model cannot honour it.
///
/// The awkward part of this feature is not setting the option - it is that most models ignore it,
/// and the ones that do not are the expensive ones. A deployment that configures high effort for
/// its analysis role and gets no deliberation has a setting that looks applied and is not, which is
/// the kind of thing that survives for months because nothing fails.
///
/// So an unsupported effort is reported. Once per model and effort, not once per call: this sits on
/// the request path, and a warning that fires on every model call is a log nobody reads and a cost
/// nobody intended.
/// </summary>
public sealed class ModelReasoningPolicy
{
    /// <summary>
    /// Models already warned about, so the log line is a notice rather than a stream.
    ///
    /// Unbounded in principle, bounded in practice by the number of configured models - a handful.
    /// Keyed by model and effort because raising the effort is a new decision worth reporting.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _warned = new(StringComparer.Ordinal);

    private readonly IOptionsMonitor<ModelReasoningOptions> _options;
    private readonly IModelCapabilityRegistry _capabilities;
    private readonly ILogger<ModelReasoningPolicy> _logger;

    public ModelReasoningPolicy(
        IOptionsMonitor<ModelReasoningOptions> options,
        IModelCapabilityRegistry capabilities,
        ILogger<ModelReasoningPolicy> logger)
    {
        _options = options;
        _capabilities = capabilities;
        _logger = logger;
    }

    /// <summary>
    /// The reasoning options for this role and model, or null to send none.
    /// </summary>
    /// <remarks>
    /// Null rather than <see cref="ReasoningEffort.None"/> for an unconfigured role. They are
    /// different instructions: null leaves the provider on its own default, while None actively
    /// tells a reasoning model not to think. Sending None everywhere by default would quietly
    /// downgrade every provider whose default is better than that.
    /// </remarks>
    public ReasoningOptions? For(ModelRole role, string modelId)
    {
        if (!_options.CurrentValue.Roles.TryGetValue(role.ToString(), out var configured)
            || string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        if (!Enum.TryParse<ReasoningEffort>(configured, ignoreCase: true, out var effort))
        {
            WarnOnce(
                $"{modelId}|invalid|{configured}",
                "Reasoning:Roles:{Role} is '{Value}', which is not a known effort level. "
                + "Expected one of {Valid}. No reasoning option was sent.",
                role, configured, string.Join(", ", Enum.GetNames<ReasoningEffort>()));

            return null;
        }

        // Opt-in, and deliberately the opposite default to the rest of the capability registry.
        //
        // Everywhere else unknown means "try it", because the cost of being wrong is a wasted
        // round trip. Here it is not: Ollama answers a thinking request to a model that cannot
        // think with an outright error - measured, with qwen2.5:1.5b returning
        // '"qwen2.5:1.5b" does not support thinking' and a 500 for every chat call. Trying it on
        // an undescribed model would take the deployment down rather than degrade it.
        //
        // So the effort is applied only to a model somebody has said can honour it. The cost of
        // that choice is a setting that does nothing until the model is described, which the
        // warning below makes visible.
        if (_capabilities.Describe(modelId).Reasoning is not true)
        {
            WarnOnce(
                $"{modelId}|{effort}",
                "The {Effort} reasoning setting for {Role} is not being applied: {Model} is not "
                + "recorded as supporting it. Set its ModelCapabilities entry to Reasoning=true if "
                + "it does - some providers fail the whole request rather than ignoring the option.",
                effort, role, modelId);

            return null;
        }

        return new ReasoningOptions { Effort = effort };
    }

    private void WarnOnce(string key, string message, params object?[] arguments)
    {
        if (_warned.TryAdd(key, 0))
        {
            _logger.LogWarning(message, arguments);
        }
    }
}
