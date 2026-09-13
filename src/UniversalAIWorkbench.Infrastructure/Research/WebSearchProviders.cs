using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Research;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Infrastructure.Research;

/// <summary>
/// What the platform does when no search provider is configured, which is the default.
///
/// A null object rather than a null reference, so the research workflow has one code path and the
/// absence of a provider is an ordinary refused result rather than a branch. The refusal names the
/// setting to change, because "search is unavailable" tells an operator nothing they can act on.
/// </summary>
public sealed class DisabledWebSearch : IWebSearch
{
    public bool IsConfigured => false;

    public Task<Result<IReadOnlyList<WebSearchHit>>> SearchAsync(
        string query, int maxResults, CancellationToken cancellationToken) =>
        Task.FromResult(Result<IReadOnlyList<WebSearchHit>>.Failure(
            Error.Validation(
                "search.not_configured",
                "Web search is not configured. Set Research:Provider and the matching endpoint or "
                + "key, and list the hosts to be fetched in Security:AllowedOutboundHosts.")));
}

/// <summary>
/// SearxNG, a self-hosted metasearch engine.
///
/// This is the local-and-free path, and the reason the platform has one at all: every commercial
/// search API needs a key and a billing relationship, which would make deep research the one
/// feature that could not be demonstrated on a laptop. SearxNG runs in a container, aggregates
/// public engines, and speaks JSON when asked.
///
/// Its endpoint is operator-configured, so unlike a page URL it is not attacker-influenced and
/// does not pass through the outbound policy - that policy exists to constrain destinations a
/// model chose. The results it returns are a different matter: every URL in them is untrusted and
/// is validated before anything is fetched.
/// </summary>
public sealed class SearxNgWebSearch : IWebSearch
{
    private readonly HttpClient _client;
    private readonly IOptionsMonitor<ResearchOptions> _options;
    private readonly ILogger<SearxNgWebSearch> _logger;

    public SearxNgWebSearch(
        HttpClient client,
        IOptionsMonitor<ResearchOptions> options,
        ILogger<SearxNgWebSearch> logger)
    {
        _client = client;
        _options = options;
        _logger = logger;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.CurrentValue.SearxNgEndpoint);

    public async Task<Result<IReadOnlyList<WebSearchHit>>> SearchAsync(
        string query, int maxResults, CancellationToken cancellationToken)
    {
        var endpoint = _options.CurrentValue.SearxNgEndpoint;

        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return Error.Validation(
                "search.not_configured", "Research:SearxNgEndpoint is not set.");
        }

        var url = $"{endpoint.TrimEnd('/')}/search"
            + $"?q={Uri.EscapeDataString(query)}&format=json&safesearch=1&language=en";

        try
        {
            using var response = await _client.GetAsync(url, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                // A SearxNG instance refuses JSON unless its settings.yml enables that format, and
                // the symptom is a 403 that otherwise looks like a network problem.
                _logger.LogWarning(
                    "SearxNG returned {Status}. If this is 403, enable the json format in settings.yml.",
                    (int)response.StatusCode);

                return Error.Dependency(
                    "search.provider_error", $"The search provider returned HTTP {(int)response.StatusCode}.");
            }

            var payload = await response.Content
                .ReadFromJsonAsync<SearxResponse>(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (payload?.Results is null)
            {
                return Error.Dependency("search.bad_response", "The search provider returned no results field.");
            }

            var hits = payload.Results
                .Where(result => !string.IsNullOrWhiteSpace(result.Url))
                .Take(maxResults)
                .Select(result => new WebSearchHit(
                    Bound(result.Title, 300),
                    result.Url!,
                    Bound(result.Content, 1000)))
                .ToList();

            return hits;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "SearxNG search failed.");
            return Error.Dependency("search.failed", "The search could not be completed.");
        }
    }

    /// <summary>
    /// Caps a field from the provider.
    ///
    /// Titles and snippets are written by the pages being described, not by the search engine, so
    /// they are untrusted text of attacker-chosen length arriving before any other bound applies.
    /// </summary>
    internal static string Bound(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    private sealed record SearxResponse(IReadOnlyList<SearxResult>? Results);

    private sealed record SearxResult(string? Title, string? Url, string? Content);
}

/// <summary>
/// Brave Search, the paid path.
///
/// Here to prove the port has more than one implementation - an abstraction with a single adapter
/// is a guess about the future rather than a seam. Brave specifically because it has an
/// independent index and a free tier, so the configuration-only switch from local to hosted can be
/// exercised without a procurement cycle.
///
/// The key is read from configuration and sent as a header. It is never logged, and never appears
/// in a URL where it would reach a request log.
/// </summary>
public sealed class BraveWebSearch : IWebSearch
{
    private const string Endpoint = "https://api.search.brave.com/res/v1/web/search";

    private readonly HttpClient _client;
    private readonly IOptionsMonitor<ResearchOptions> _options;
    private readonly ILogger<BraveWebSearch> _logger;

    public BraveWebSearch(
        HttpClient client,
        IOptionsMonitor<ResearchOptions> options,
        ILogger<BraveWebSearch> logger)
    {
        _client = client;
        _options = options;
        _logger = logger;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.CurrentValue.ApiKey);

    public async Task<Result<IReadOnlyList<WebSearchHit>>> SearchAsync(
        string query, int maxResults, CancellationToken cancellationToken)
    {
        var key = _options.CurrentValue.ApiKey;

        if (string.IsNullOrWhiteSpace(key))
        {
            return Error.Validation("search.not_configured", "Research:ApiKey is not set.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{Endpoint}?q={Uri.EscapeDataString(query)}&count={Math.Clamp(maxResults, 1, 20)}");

        request.Headers.Add("X-Subscription-Token", key);
        request.Headers.Add("Accept", "application/json");

        try
        {
            using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                // The status is reported; the body is not. An authentication failure body can echo
                // the key back, and this error reaches an API response.
                _logger.LogWarning("Brave search returned {Status}.", (int)response.StatusCode);

                return Error.Dependency(
                    "search.provider_error", $"The search provider returned HTTP {(int)response.StatusCode}.");
            }

            var payload = await response.Content
                .ReadFromJsonAsync<BraveResponse>(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var results = payload?.Web?.Results;

            if (results is null)
            {
                return Error.Dependency("search.bad_response", "The search provider returned no results.");
            }

            var hits = results
                .Where(result => !string.IsNullOrWhiteSpace(result.Url))
                .Take(maxResults)
                .Select(result => new WebSearchHit(
                    SearxNgWebSearch.Bound(result.Title, 300),
                    result.Url!,
                    SearxNgWebSearch.Bound(result.Description, 1000)))
                .ToList();

            return hits;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "Brave search failed.");
            return Error.Dependency("search.failed", "The search could not be completed.");
        }
    }

    private sealed record BraveResponse(BraveWeb? Web);

    private sealed record BraveWeb(IReadOnlyList<BraveResult>? Results);

    private sealed record BraveResult(string? Title, string? Url, string? Description);
}
