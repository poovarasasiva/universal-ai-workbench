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
    private readonly bool _allowForHighRisk;
    private readonly ILogger _logger;

    public FallbackChatClient(
        IChatClient primary,
        IChatClient fallback,
        string primaryModelId,
        string fallbackModelId,
        ILogger logger,
        bool allowForHighRisk = false)
        : base(primary)
    {
        _fallback = fallback;
        _primaryModelId = primaryModelId;
        _fallbackModelId = fallbackModelId;
        _allowForHighRisk = allowForHighRisk;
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
    /// Streaming falls back only while nothing has been emitted yet.
    ///
    /// Once a token has reached the caller the answer has begun, and restarting on another model
    /// would splice two different answers into one stream. Failing at that point is the honest
    /// outcome: the caller has already seen where it stopped.
    /// </summary>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var emitted = false;
        Exception? failure = null;

        // Obtaining the stream is inside the guarded region too: a client may throw synchronously
        // from this call rather than from the first MoveNextAsync, and both are the same failure
        // as far as the caller is concerned.
        IAsyncEnumerator<ChatResponseUpdate>? enumerator = null;

        try
        {
            enumerator = base.GetStreamingResponseAsync(messages, options, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception ex) when (ShouldFallBack(ex, options, cancellationToken))
        {
            failure = ex;
        }

        if (enumerator is not null)
        {
            try
            {
                while (true)
                {
                    ChatResponseUpdate? update = null;

                    // C# does not allow yielding from a catch, so the failure is captured here and
                    // acted on after the loop.
                    try
                    {
                        if (await enumerator.MoveNextAsync().ConfigureAwait(false))
                        {
                            update = enumerator.Current;
                        }
                    }
                    catch (Exception ex) when (!emitted && ShouldFallBack(ex, options, cancellationToken))
                    {
                        failure = ex;
                    }

                    if (failure is not null || update is null)
                    {
                        break;
                    }

                    emitted = true;
                    yield return update;
                }
            }
            finally
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (failure is null)
        {
            yield break;
        }

        _logger.LogWarning(
            failure,
            "Primary model {Primary} unavailable before the first token; streaming from {Fallback}.",
            _primaryModelId, _fallbackModelId);

        await foreach (var fallbackUpdate in _fallback
            .GetStreamingResponseAsync(messages, WithFallbackModel(options), cancellationToken)
            .ConfigureAwait(false))
        {
            fallbackUpdate.AdditionalProperties ??= [];
            fallbackUpdate.AdditionalProperties[DegradedKey] = true;
            yield return fallbackUpdate;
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

        if (!_allowForHighRisk
            && options?.AdditionalProperties?.TryGetValue(HighRiskKey, out var highRisk) == true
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
