using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>
/// Falls back to a secondary model when the primary is unavailable.
///
/// Fallback trades answer quality for availability. That is a reasonable trade for a summary and
/// an unreasonable one for an irreversible action, so it is opt-in per call rather than a blanket
/// behaviour - and a caller performing high-risk work opts out.
///
/// A downgrade is never silent. It is logged and recorded on the response, because an answer
/// produced by a weaker model than the caller asked for is a different answer, and a consumer that
/// cannot tell has no way to weigh it.
/// </summary>
public sealed class FallbackChatClient : DelegatingChatClient
{
    /// <summary>Set on a response that was produced by the fallback model.</summary>
    public const string DegradedKey = "workbench.degraded";

    private readonly IChatClient _fallback;
    private readonly string _primaryModelId;
    private readonly string _fallbackModelId;
    private readonly ILogger _logger;

    public FallbackChatClient(
        IChatClient primary,
        IChatClient fallback,
        string primaryModelId,
        string fallbackModelId,
        ILogger logger)
        : base(primary)
    {
        _fallback = fallback;
        _primaryModelId = primaryModelId;
        _fallbackModelId = fallbackModelId;
        _logger = logger;
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ShouldFallBack(ex, options, cancellationToken))
        {
            _logger.LogWarning(
                ex,
                "Primary model {Primary} unavailable; falling back to {Fallback}.",
                _primaryModelId, _fallbackModelId);

            var response = await _fallback
                .GetResponseAsync(messages, WithFallbackModel(options), cancellationToken)
                .ConfigureAwait(false);

            response.AdditionalProperties ??= [];
            response.AdditionalProperties[DegradedKey] = true;

            return response;
        }
    }

    /// <summary>
    /// Decides whether falling back is appropriate for this failure and this call.
    ///
    /// Cancellation is never a fallback case: the caller asked to stop, and retrying on another
    /// model would do work nobody wants. A high-risk call opts out entirely, so a destructive
    /// action fails loudly rather than proceeding on a model the operator did not choose for it.
    /// </summary>
    private bool ShouldFallBack(Exception ex, ChatOptions? options, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || ex is OperationCanceledException)
        {
            return false;
        }

        if (options?.AdditionalProperties?.TryGetValue(HighRiskKey, out var highRisk) == true
            && highRisk is true)
        {
            _logger.LogWarning(
                "Primary model {Primary} unavailable for a high-risk call; failing rather than degrading.",
                _primaryModelId);

            return false;
        }

        return true;
    }

    private ChatOptions? WithFallbackModel(ChatOptions? options)
    {
        if (options is null)
        {
            return new ChatOptions { ModelId = _fallbackModelId };
        }

        var clone = options.Clone();
        clone.ModelId = _fallbackModelId;
        return clone;
    }

    /// <summary>
    /// Marks a call as high-risk, which disables fallback for it.
    /// </summary>
    public const string HighRiskKey = "workbench.high_risk";
}
