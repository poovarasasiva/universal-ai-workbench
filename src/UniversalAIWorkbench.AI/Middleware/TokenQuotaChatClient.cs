using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Quotas;

namespace UniversalAIWorkbench.AI.Middleware;

/// <summary>
/// Enforces the per-tenant daily token budget on every model call.
///
/// In the pipeline rather than at the entry points, because the pipeline is the one place every
/// model call passes through. A quota checked at the API boundary would miss the several calls a
/// single workflow makes after that boundary is behind it - and a workflow is precisely where the
/// tokens go.
///
/// Checked before the call, recorded after. A tenant can therefore overrun by at most one
/// request's worth of tokens: the cost of a call is not known until it returns, and reserving an
/// estimate up front would refuse work the tenant was entitled to whenever the estimate ran high.
/// Overshooting by one bounded request is the cheaper error.
/// </summary>
internal sealed class TokenQuotaChatClient : DelegatingChatClient
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TokenQuotaChatClient> _logger;

    /// <summary>
    /// Takes a scope factory rather than the guard itself.
    ///
    /// The pipeline is a singleton - one instance shared by every request, which is what makes it
    /// the right place to meter - and the guard reaches the database through scoped services.
    /// Capturing a scoped service in a singleton is the classic way to end up with one DbContext
    /// shared across every concurrent request in the process.
    /// </summary>
    public TokenQuotaChatClient(
        IChatClient innerClient, IServiceScopeFactory scopeFactory, ILogger<TokenQuotaChatClient> logger)
        : base(innerClient)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var tenantId = await EnsureBudgetAsync(cancellationToken).ConfigureAwait(false);

        var response = await base.GetResponseAsync(messages, options, cancellationToken)
            .ConfigureAwait(false);

        await RecordAsync(tenantId, response.ModelId ?? options?.ModelId, response.Usage, cancellationToken)
            .ConfigureAwait(false);

        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var tenantId = await EnsureBudgetAsync(cancellationToken).ConfigureAwait(false);

        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken)
                           .ConfigureAwait(false))
        {
            foreach (var content in update.Contents)
            {
                if (content is UsageContent usage)
                {
                    // Recorded as it arrives rather than accumulated, so a stream the caller
                    // abandons halfway still bills for what was generated.
                    await RecordAsync(
                            tenantId,
                            update.ModelId ?? options?.ModelId,
                            usage.Details,
                            cancellationToken).ConfigureAwait(false);
                }
            }

            yield return update;
        }
    }

    /// <summary>
    /// Returns the tenant to bill, or null when the call cannot be attributed.
    /// </summary>
    private async Task<string?> EnsureBudgetAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var guard = scope.ServiceProvider.GetRequiredService<TokenQuotaGuard>();

        if (!guard.IsEnabled)
        {
            return null;
        }

        var tenantId = AmbientTenant.Current;

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            // An unattributable call - a startup task, a health probe, a test. Allowed through
            // rather than blocked: refusing every call without a tenant would break anything that
            // legitimately runs outside a request, and blocking on an unknown identity is a denial
            // of service rather than a quota.
            //
            // Logged, because an unattributed model call is unmetered capacity and someone should
            // be able to see whether that is happening often.
            _logger.LogDebug("A model call had no ambient tenant; it is not counted against any quota.");
            return null;
        }

        var decision = await guard
            .CheckAsync(tenantId, AmbientUser.Current, cancellationToken)
            .ConfigureAwait(false);

        if (!decision.IsSuccess)
        {
            throw new TokenQuotaExceededException(decision.Error!.Message, decision.Error.Code);
        }

        return tenantId;
    }

    private async Task RecordAsync(
        string? tenantId, string? modelId, UsageDetails? usage, CancellationToken cancellationToken)
    {
        if (tenantId is null || usage is null)
        {
            return;
        }

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();

            await scope.ServiceProvider.GetRequiredService<TokenQuotaGuard>()
                .RecordAsync(
                    tenantId,
                    AmbientUser.Current,
                    usage.InputTokenCount ?? 0,
                    usage.OutputTokenCount ?? 0,

                    // Priced here, where the model is known. An unpriced model contributes zero,
                    // which makes the recorded spend a floor on the bill rather than a guess at
                    // it - the one direction a cost figure may safely be wrong in.
                    scope.ServiceProvider
                        .GetRequiredService<IOptionsMonitor<PricingOptions>>()
                        .CurrentValue
                        .CostOf(
                            modelId ?? "unknown",
                            usage.InputTokenCount ?? 0,
                            usage.OutputTokenCount ?? 0) ?? 0m,
                    // Not the caller's token: the work is finished and the tokens are spent, so a
                    // cancelled request must still be accounted for. Otherwise cancelling becomes
                    // the way to use the model for free.
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Accounting must never fail the answer the user already has. A dropped record means
            // slightly under-counted usage, which is a far better outcome than a completed model
            // call turning into a 500.
            _logger.LogError(ex, "Failed to record token usage for tenant {TenantId}.", tenantId);
        }
    }
}
