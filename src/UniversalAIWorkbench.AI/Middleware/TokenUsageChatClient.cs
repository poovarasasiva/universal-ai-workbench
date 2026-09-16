using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Workflows;

namespace UniversalAIWorkbench.AI.Middleware;

/// <summary>
/// Delegating client that forwards reported token usage to <see cref="TokenUsageTracker"/>.
/// It observes only - it never alters the request or response.
/// </summary>
internal sealed class TokenUsageChatClient : DelegatingChatClient
{
    private readonly TokenUsageTracker _tracker;
    private readonly IOptionsMonitor<PricingOptions> _pricing;

    public TokenUsageChatClient(
        IChatClient innerClient, TokenUsageTracker tracker, IOptionsMonitor<PricingOptions> pricing)
        : base(innerClient)
    {
        _tracker = tracker;
        _pricing = pricing;
    }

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
        var model = modelId ?? "unknown";

        _tracker.Record(model, usage?.InputTokenCount, usage?.OutputTokenCount);

        // Also to the run's ledger, when this call belongs to a run. Null outside one - a chat
        // request, a startup task - and then there is nothing to attribute the tokens to.
        var ledger = AmbientRunTokens.Current;

        if (ledger is null)
        {
            return;
        }

        ledger.Add(usage?.InputTokenCount, usage?.OutputTokenCount);

        // Priced here, where the model that did the work is known. Costing the run's token totals
        // afterwards would need one price for a run that may have used several models.
        ledger.AddCost(_pricing.CurrentValue.CostOf(
            model,
            usage?.InputTokenCount ?? 0,
            usage?.OutputTokenCount ?? 0));
    }
}
