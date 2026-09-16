using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Quotas;

/// <summary>
/// Thrown when a tenant's daily token budget is spent. Mapped to 429 at the edge.
///
/// An exception rather than a Result because it is raised from inside <c>IChatClient</c>, whose
/// contract returns a <c>ChatResponse</c> and has nowhere to put a refusal. Every caller of the
/// model - chat, structured output, each agent - would otherwise have to learn about quotas, which
/// is exactly the coupling that enforcing this in one place avoids.
///
/// It lives here rather than beside the middleware that throws it because the workflow engine has
/// to recognise it too, and the engine is in this layer. Putting it in the AI project would mean
/// Application referencing AI, which is the wrong direction - so a workflow killed by a quota
/// would have reported only "the workflow failed", with the reason visible in the logs and nowhere
/// a user could see it.
/// </summary>
public sealed class TokenQuotaExceededException : Exception
{
    public TokenQuotaExceededException(string message, string code = "quota.tokens_exhausted")
        : base(message) => Code = code;

    /// <summary>
    /// The stable error code, carried so the response says which allowance ran out.
    ///
    /// Without it the handler reported every exhausted budget as quota.tokens_exhausted while the
    /// message spoke about money - a client matching on the code would have handled a spending
    /// limit as a token limit, and the two have different remedies.
    /// </summary>
    public string Code { get; }
}

/// <param name="Used">Tokens already consumed by this tenant today.</param>
/// <param name="Limit">The configured daily budget, or null when quotas are off.</param>
public sealed record QuotaState(long Used, long? Limit)
{
    public bool IsExhausted => Limit is { } limit && Used >= limit;

    public long? Remaining => Limit is { } limit ? Math.Max(0, limit - Used) : null;
}

/// <summary>
/// Per-tenant token accounting.
///
/// Backed by the database rather than the cache, deliberately. A quota kept in a cache resets
/// whenever the cache does, so the way around it is to wait for an eviction - which makes it a
/// speed bump rather than a limit. The write volume is trivial: one row per tenant per day.
/// </summary>
public interface ITokenQuotaStore
{
    Task<long> GetUsedAsync(string tenantId, DateOnly day, CancellationToken cancellationToken);

    /// <summary>What the tenant has spent today, and what one of its users has.</summary>
    Task<(decimal Tenant, decimal User)> GetSpendAsync(
        string tenantId, string userId, DateOnly day, CancellationToken cancellationToken);

    /// <summary>
    /// Adds usage atomically, creating the day's row if it does not exist.
    ///
    /// Must be atomic rather than read-modify-write: several model calls for one tenant run
    /// concurrently, and a lost update here is a tenant that quietly gets more than its budget.
    /// </summary>
    Task AddAsync(
        string tenantId,
        string userId,
        DateOnly day,
        long inputTokens,
        long outputTokens,
        decimal cost,
        CancellationToken cancellationToken);
}

/// <summary>
/// Decides whether a tenant may make another model call.
///
/// This is the control the rate limiter cannot provide. Request rate bounds how *often* a caller
/// can ask; it says nothing about size, so a caller making a few enormous requests consumes far
/// more model capacity than one making many small ones while staying comfortably inside every
/// request limit. On a metered provider that is the difference between a bounded bill and an
/// unbounded one.
///
/// Checked before a call and recorded after it, which means a tenant can overrun its budget by at
/// most the size of one request. Reserving tokens up front would avoid that, but the cost of a
/// call is not known until it returns - the alternative is to estimate, and an estimate that is
/// too high refuses work the tenant was entitled to. Overshooting by one request is the cheaper
/// error, and it is bounded by MaxOutputBytes anyway.
/// </summary>
public sealed class TokenQuotaGuard
{
    private readonly ITokenQuotaStore _store;
    private readonly IOptionsMonitor<QuotaOptions> _options;
    private readonly ILogger<TokenQuotaGuard> _logger;

    public TokenQuotaGuard(
        ITokenQuotaStore store,
        IOptionsMonitor<QuotaOptions> options,
        ILogger<TokenQuotaGuard> logger)
    {
        _store = store;
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Whether any allowance is configured - tokens or money.
    ///
    /// All three, not just the token one. The metering middleware skips both the check and the
    /// recording when this is false, so a deployment that set only a cost budget would have its
    /// spend neither counted nor enforced: the budget would sit in configuration looking applied
    /// and stop nothing. Found by setting exactly that and watching no usage row appear.
    /// </summary>
    public bool IsEnabled
    {
        get
        {
            var options = _options.CurrentValue;

            return options.DailyTokensPerTenant > 0
                || options.DailyCostPerTenant > 0
                || options.DailyCostPerUser > 0;
        }
    }

    public async Task<QuotaState> GetStateAsync(string tenantId, CancellationToken cancellationToken)
    {
        var limit = _options.CurrentValue.DailyTokensPerTenant;

        if (limit <= 0)
        {
            return new QuotaState(0, null);
        }

        var used = await _store.GetUsedAsync(tenantId, Today(), cancellationToken).ConfigureAwait(false);

        return new QuotaState(used, limit);
    }

    /// <summary>
    /// Refuses the call when the tenant's budget is already spent.
    ///
    /// A Result rather than an exception, because being out of budget is an expected outcome that
    /// a caller should report to the user, not a fault.
    /// </summary>
    public async Task<Result> CheckAsync(
        string tenantId, string? userId, CancellationToken cancellationToken)
    {
        var state = await GetStateAsync(tenantId, cancellationToken).ConfigureAwait(false);

        if (state.IsExhausted)
        {
            _logger.LogWarning(
                "Tenant {TenantId} has used {Used} of {Limit} tokens today; refusing further model calls.",
                tenantId, state.Used, state.Limit);

            return Error.RateLimited(
                "quota.tokens_exhausted",
                $"This tenant has used its daily allowance of {state.Limit:N0} model tokens. "
                + "It resets at midnight UTC.");
        }

        return await CheckSpendAsync(tenantId, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Refuses when the tenant or the person has spent their daily money allowance.
    ///
    /// Money as well as tokens, because they stop tracking each other as soon as more than one
    /// model is in use: the same token count is a different bill on a large model than on a small
    /// one, and it is the bill somebody is accountable for.
    ///
    /// Only priced calls count. A deployment running entirely on local models has a spend of zero
    /// and is bounded by the token allowance instead - which is the honest outcome, since nobody
    /// has said those calls cost anything.
    /// </summary>
    private async Task<Result> CheckSpendAsync(
        string tenantId, string? userId, CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;

        if (options.DailyCostPerTenant <= 0 && options.DailyCostPerUser <= 0)
        {
            return Result.Success();
        }

        var (tenantSpend, userSpend) = await _store
            .GetSpendAsync(tenantId, userId ?? string.Empty, Today(), cancellationToken)
            .ConfigureAwait(false);

        if (options.DailyCostPerTenant > 0 && tenantSpend >= options.DailyCostPerTenant)
        {
            _logger.LogWarning(
                "Tenant {TenantId} has spent {Spent} of {Limit} today; refusing further model calls.",
                tenantId, tenantSpend, options.DailyCostPerTenant);

            return Error.RateLimited(
                "quota.cost_exhausted",
                $"This tenant has spent its daily allowance of {options.DailyCostPerTenant}. "
                + "It resets at midnight UTC.");
        }

        // The personal allowance applies to a person, so background work - which has no user -
        // is bounded by the tenant's allowance alone. Charging unattributed work to whichever
        // person last touched the flow would be worse than not charging it to anybody.
        if (options.DailyCostPerUser > 0
            && !string.IsNullOrEmpty(userId)
            && userSpend >= options.DailyCostPerUser)
        {
            _logger.LogWarning(
                "{UserId} has spent {Spent} of {Limit} today; refusing further model calls.",
                userId, userSpend, options.DailyCostPerUser);

            return Error.RateLimited(
                "quota.user_cost_exhausted",
                $"You have spent your daily allowance of {options.DailyCostPerUser}. "
                + "It resets at midnight UTC.");
        }

        return Result.Success();
    }

    public Task RecordAsync(
        string tenantId,
        string? userId,
        long inputTokens,
        long outputTokens,
        decimal cost,
        CancellationToken cancellationToken) =>
        inputTokens + outputTokens <= 0
            ? Task.CompletedTask
            : _store.AddAsync(
                tenantId, userId ?? string.Empty, Today(), inputTokens, outputTokens, cost,
                cancellationToken);

    /// <summary>
    /// UTC, not local time.
    ///
    /// A budget that resets on the server's local midnight is a budget that resets at a different
    /// moment for every tenant, and twice a year for some of them.
    /// </summary>
    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow);
}
