using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Research;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities.Business;

public sealed class WebSearchArguments
{
    [Required]
    [StringLength(400, MinimumLength = 2)]
    public string Query { get; set; } = string.Empty;

    [Range(1, 20)]
    public int MaxResults { get; set; } = 5;
}

/// <summary>
/// Searches the web for candidate sources.
///
/// A capability rather than a service the workflow calls directly, so it goes through the invoker
/// like everything else: the caller's permission is checked, the call is timed out, the result is
/// bounded, and every invocation is audited. Web access is exactly the kind of thing that should
/// be visible in an audit trail afterwards.
///
/// Read risk: it makes no change anywhere. It does make an outbound request, which is why it needs
/// its own permission rather than riding on a general read grant - "may query our systems" and
/// "may cause our servers to talk to the internet" are different decisions.
/// </summary>
public sealed class WebSearchCapability : Capability<WebSearchArguments>
{
    private readonly IWebSearch _search;

    public WebSearchCapability(IWebSearch search) => _search = search;

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "web_search",
        Description =
            "Searches the public web and returns candidate pages with titles, URLs and short "
            + "snippets. Snippets are summaries only - use fetch_page to read a source before "
            + "relying on what it says.",
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.ResearchExecute,

        // Not exposed over MCP. An external MCP client reaching this would be using this
        // deployment's network position and search quota to run its own searches.
        ExposeViaMcp = false,
        Timeout = TimeSpan.FromSeconds(20),
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "query": {
                  "type": "string",
                  "description": "What to search for. A focused phrase works better than a whole question."
                },
                "maxResults": {
                  "type": "integer",
                  "description": "Maximum results to return (1-20). Defaults to 5.",
                  "minimum": 1,
                  "maximum": 20
                }
              },
              "required": ["query"],
              "additionalProperties": false
            }
            """)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        WebSearchArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        var results = await _search
            .SearchAsync(arguments.Query, Math.Clamp(arguments.MaxResults, 1, 20), cancellationToken)
            .ConfigureAwait(false);

        if (!results.IsSuccess)
        {
            return Result<CapabilityOutput>.Failure(results.Error!);
        }

        return new CapabilityOutput(
            results.Value,
            $"Searched the web for '{Summarise(arguments.Query)}': {results.Value.Count} result(s).");
    }

    /// <summary>Keeps the audit line readable when a model writes a paragraph-long query.</summary>
    private static string Summarise(string query) =>
        query.Length > 80 ? query[..80] + "..." : query;
}

public sealed class FetchPageArguments
{
    [Required]
    [StringLength(2048, MinimumLength = 8)]
    public string Url { get; set; } = string.Empty;
}

/// <summary>
/// Reads one web page as text.
///
/// The URL is deliberately not constrained by the schema beyond its length. Validating it here
/// with a regex would be security theatre: the real decision is whether this deployment may
/// contact that destination at all, and that belongs to <see cref="OutboundUrlPolicy"/>, which
/// knows about schemes, ports, allow-listed hosts and address ranges. A second, weaker check in
/// front of it would only create somewhere for the two to disagree.
///
/// What comes back is untrusted text written by whoever controls the page. It is labelled as such
/// wherever it enters a prompt, and it never becomes an instruction.
/// </summary>
public sealed class FetchPageCapability : Capability<FetchPageArguments>
{
    private readonly IWebContentFetcher _fetcher;
    private readonly IOptionsMonitor<ResearchOptions> _options;

    public FetchPageCapability(IWebContentFetcher fetcher, IOptionsMonitor<ResearchOptions> options)
    {
        _fetcher = fetcher;
        _options = options;
    }

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "fetch_page",
        Description =
            "Fetches one web page and returns its readable text. Only pages on hosts this "
            + "deployment permits can be read; anything else is refused.",
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.ResearchExecute,
        ExposeViaMcp = false,
        Timeout = TimeSpan.FromSeconds(30),
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "url": {
                  "type": "string",
                  "description": "Absolute http or https URL of the page to read."
                }
              },
              "required": ["url"],
              "additionalProperties": false
            }
            """)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        FetchPageArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        var page = await _fetcher.FetchAsync(arguments.Url, cancellationToken).ConfigureAwait(false);

        if (!page.IsSuccess)
        {
            return Result<CapabilityOutput>.Failure(page.Error!);
        }

        var options = _options.CurrentValue;

        // Bounded again here, independently of the fetcher. The fetcher's limit protects the
        // process; this one protects the prompt, and they are free to differ - a tool result going
        // into a context window has a much smaller budget than a download.
        var text = page.Value.Text.Length > options.MaxPageCharacters
            ? page.Value.Text[..options.MaxPageCharacters]
            : page.Value.Text;

        return new CapabilityOutput(
            new
            {
                url = page.Value.FinalUrl,
                title = page.Value.Title,
                text,
                truncated = page.Value.Truncated || text.Length < page.Value.Text.Length
            },

            // The final URL, not the requested one: after a redirect they differ, and the audit
            // trail should record what was actually read.
            $"Read {page.Value.FinalUrl} ({text.Length:N0} characters).");
    }
}
