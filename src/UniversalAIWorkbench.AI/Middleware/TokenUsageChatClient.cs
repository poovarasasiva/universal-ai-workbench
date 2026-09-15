using Microsoft.Extensions.AI;
using UniversalAIWorkbench.Application.Workflows;

namespace UniversalAIWorkbench.AI.Middleware;

/// <summary>
/// Delegating client that forwards reported token usage to <see cref="TokenUsageTracker"/>.
/// It observes only - it never alters the request or response.
/// </summary>
internal sealed class TokenUsageChatClient : DelegatingChatClient
{
    private readonly TokenUsageTracker _tracker;

    public TokenUsageChatClient(IChatClient innerClient, TokenUsageTracker tracker)
        : base(innerClient) => _tracker = tracker;

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        Record(response.ModelId ?? options?.ModelId, response.Usage);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken)
                           .ConfigureAwait(false))
        {
            foreach (var content in update.Contents)
            {
                if (content is UsageContent usage)
                {
                    Record(update.ModelId ?? options?.ModelId, usage.Details);
                }
            }

            yield return update;
        }
    }

    private void Record(string? modelId, UsageDetails? usage)
    {
        _tracker.Record(modelId ?? "unknown", usage?.InputTokenCount, usage?.OutputTokenCount);

        // Also to the run's ledger, when this call belongs to a run. Null outside one - a chat
        // request, a startup task - and then there is nothing to attribute the tokens to.
        AmbientRunTokens.Current?.Add(usage?.InputTokenCount, usage?.OutputTokenCount);
    }
}
