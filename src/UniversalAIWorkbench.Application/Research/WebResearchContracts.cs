using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Research;

/// <param name="RequestedUrl">What the caller asked for, before any redirect.</param>
/// <param name="FinalUrl">
/// Where the content actually came from. Different from the requested URL when redirects were
/// followed, and it is the one a citation must point at - citing the requested URL would attribute
/// content to a page that did not serve it.
/// </param>
public sealed record FetchedPage(
    string RequestedUrl,
    string FinalUrl,
    string Title,
    string Text,
    bool Truncated);

/// <param name="Snippet">The engine's own summary. Untrusted text, like the page itself.</param>
public sealed record WebSearchHit(string Title, string Url, string Snippet);

/// <summary>
/// Fetches the readable text of a web page.
///
/// A port rather than an HttpClient handed around, because every call has to pass the outbound
/// policy and the size, time and content-type bounds, and a raw HttpClient in reach of a workflow
/// is a way to make a request that skips all of them.
/// </summary>
public interface IWebContentFetcher
{
    Task<Result<FetchedPage>> FetchAsync(string url, CancellationToken cancellationToken);
}

/// <summary>
/// Finds candidate pages for a query.
///
/// Separate from fetching because the two have different trust properties and different failure
/// modes: a search engine is a configured, known service, while the pages it returns are arbitrary
/// and attacker-influenceable - a result can be ranked into view by someone who wants it read.
/// </summary>
public interface IWebSearch
{
    /// <summary>False when no provider is configured, so callers can refuse early and clearly.</summary>
    bool IsConfigured { get; }

    Task<Result<IReadOnlyList<WebSearchHit>>> SearchAsync(
        string query, int maxResults, CancellationToken cancellationToken);
}
