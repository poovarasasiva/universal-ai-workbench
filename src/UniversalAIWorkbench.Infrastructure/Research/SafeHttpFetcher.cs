using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Research;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Infrastructure.Research;

/// <summary>
/// The only place in the platform that turns a model-supplied URL into an outbound request.
///
/// <see cref="OutboundUrlPolicy"/> decides what is permitted; this class makes sure the request
/// that actually happens is the one that was permitted. Those are different problems, and the gap
/// between them is where the interesting bypasses live:
///
///   - Automatic redirects are off. A 302 is a second URL, chosen by the remote server rather than
///     by the operator, so each hop is validated as if it had been requested directly. Left to
///     HttpClient, an allow-listed page redirecting to 169.254.169.254 would be followed without
///     anything checking.
///
///   - The connect callback re-checks the address at the moment the socket is opened. Validating a
///     hostname and then letting the stack resolve it independently leaves a rebinding window, in
///     which the answer that passed validation and the answer that gets dialled are not the same
///     record. Checking the address being connected to closes it, because there is no later
///     resolution to differ.
///
///   - The body is bounded while it is read, not by trusting Content-Length. A header is a claim
///     by the remote server; a server that wants to exhaust memory simply understates it.
/// </summary>
public sealed class SafeHttpFetcher : IWebContentFetcher, IDisposable
{
    /// <summary>
    /// What is worth reading. An allow-list, because the interesting responses are the ones that
    /// are not documents at all - an endpoint that streams, or a type chosen so a parser somewhere
    /// treats the bytes as something executable.
    /// </summary>
    private static readonly string[] ReadableTypes =
        ["text/html", "text/plain", "application/xhtml+xml", "text/markdown", "application/json"];

    private readonly HttpClient _client;
    private readonly IOptionsMonitor<ResearchOptions> _options;
    private readonly OutboundUrlPolicy _policy;
    private readonly ILogger<SafeHttpFetcher> _logger;

    public SafeHttpFetcher(
        IOptionsMonitor<ResearchOptions> options,
        OutboundUrlPolicy policy,
        ILogger<SafeHttpFetcher> logger)
    {
        _options = options;
        _policy = policy;
        _logger = logger;

        var handler = new SocketsHttpHandler
        {
            // Off deliberately. See the class remarks: a redirect is a new destination and gets
            // the same scrutiny as the first one.
            AllowAutoRedirect = false,

            // No cookie jar. Research fetches carry no identity, and a container that persisted
            // cookies across tenants would be a cross-tenant channel through a third-party site.
            UseCookies = false,

            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectAsync
        };

        _client = new HttpClient(handler);

        // Honest rather than disguised. A site that does not want automated reads can identify and
        // refuse these, which is the arrangement that keeps the fetcher welcome.
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("UniversalAIWorkbench/1.0 (+research)");
        _client.DefaultRequestHeaders.Accept.ParseAdd("text/html, text/plain;q=0.9, */*;q=0.1");
    }

    /// <summary>
    /// Resolves and connects by hand so every candidate address is checked before it is dialled.
    ///
    /// A host with several A records is checked record by record: one resolving inward disqualifies
    /// that address rather than the whole attempt, but nothing inward is ever connected to.
    /// </summary>
    private static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;

        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);

        var permitted = addresses.Where(OutboundUrlPolicy.IsPublicAddress).ToArray();

        if (permitted.Length == 0)
        {
            // An exception rather than a Result: this runs inside the HTTP stack, where there is
            // no other way to refuse. FetchAsync turns it back into a clean error.
            throw new OutboundBlockedException(
                $"'{host}' resolves only to addresses that are not permitted destinations.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

        try
        {
            // Connected to the checked address, not to the hostname: re-resolving here would
            // reopen the window this callback exists to close.
            await socket.ConnectAsync(permitted, context.DnsEndPoint.Port, cancellationToken)
                .ConfigureAwait(false);

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<Result<FetchedPage>> FetchAsync(string url, CancellationToken cancellationToken)
    {
        var validated = _policy.Validate(url);
        if (!validated.IsSuccess)
        {
            return Result<FetchedPage>.Failure(validated.Error!);
        }

        var options = _options.CurrentValue;
        var current = validated.Value;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.FetchTimeoutSeconds));

        try
        {
            for (var hop = 0; hop <= options.MaxRedirects; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, current);

                var response = await _client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);

                using (response)
                {
                    if (IsRedirect(response.StatusCode))
                    {
                        var next = ResolveRedirect(current, response.Headers.Location);

                        if (next is null)
                        {
                            return Error.Dependency(
                                "fetch.bad_redirect", "The server redirected to a location that could not be read.");
                        }

                        // The whole point of AllowAutoRedirect being off. The new destination is
                        // the remote server's choice, so it earns a full check rather than a
                        // scheme-and-host glance.
                        var redirectCheck = _policy.Validate(next);
                        if (!redirectCheck.IsSuccess)
                        {
                            _logger.LogWarning(
                                "Refused a redirect from {From} to a destination that is not permitted.",
                                current.GetLeftPart(UriPartial.Authority));

                            return Result<FetchedPage>.Failure(redirectCheck.Error!);
                        }

                        current = next;
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        return Error.Dependency(
                            "fetch.http_error", $"The page returned HTTP {(int)response.StatusCode}.");
                    }

                    var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;

                    if (!ReadableTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
                    {
                        return Error.Validation(
                            "fetch.unreadable_type",
                            $"The page is '{mediaType}', which is not readable text.");
                    }

                    var body = await ReadBoundedAsync(response, options.MaxPageBytes, timeout.Token)
                        .ConfigureAwait(false);

                    var extracted = HtmlTextExtractor.Extract(body.Text, options.MaxPageCharacters);

                    if (extracted.Text.Trim().Length == 0)
                    {
                        return Error.Validation(
                            "fetch.no_text", "The page contained no readable text.");
                    }

                    return new FetchedPage(
                        RequestedUrl: validated.Value.ToString(),
                        FinalUrl: current.ToString(),
                        Title: extracted.Title,
                        Text: extracted.Text,
                        Truncated: body.Truncated || extracted.Truncated);
                }
            }

            return Error.Dependency(
                "fetch.too_many_redirects", $"The page redirected more than {options.MaxRedirects} times.");
        }
        catch (Exception ex) when (FindBlocked(ex) is { } blocked)
        {
            // Matched anywhere in the chain, not just at the top.
            //
            // The connect callback runs inside the HTTP stack, which wraps whatever it throws in an
            // HttpRequestException. Catching only the bare type meant the refusal was real - nothing
            // was ever connected to - but it was reported as "the page could not be retrieved",
            // indistinguishable from the site being down. A security refusal that reads as a
            // network blip is one nobody investigates.
            _logger.LogWarning("Blocked an outbound connection: {Reason}", blocked.Message);

            return Error.Validation(
                "fetch.address_not_allowed", "That host does not resolve to a permitted destination.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error.Dependency(
                "fetch.timeout", $"The page did not respond within {options.FetchTimeoutSeconds} seconds.");
        }
        catch (HttpRequestException ex)
        {
            // The message is logged, not returned. A connection error names internal hostnames and
            // addresses, which is the very information an SSRF probe is trying to collect - and
            // returning it would make a blocked request informative anyway.
            _logger.LogWarning(ex, "Fetch failed for {Host}.", current.Host);

            return Error.Dependency("fetch.failed", "The page could not be retrieved.");
        }
    }

    /// <summary>
    /// Walks the exception chain for a block raised by the connect callback.
    ///
    /// Bounded rather than recursive: an exception chain is data too, and a cycle or a very deep
    /// chain should not turn error handling into the failure.
    /// </summary>
    private static OutboundBlockedException? FindBlocked(Exception? exception)
    {
        for (var depth = 0; exception is not null && depth < 10; depth++)
        {
            if (exception is OutboundBlockedException blocked)
            {
                return blocked;
            }

            exception = exception.InnerException;
        }

        return null;
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>
    /// Resolves a Location header, which may be relative, against the URL that produced it.
    ///
    /// Returns null rather than guessing: a Location that will not parse is a broken response, and
    /// inventing a destination for it would mean requesting somewhere nobody chose.
    /// </summary>
    private static Uri? ResolveRedirect(Uri current, Uri? location)
    {
        if (location is null)
        {
            return null;
        }

        return location.IsAbsoluteUri
            ? location
            : Uri.TryCreate(current, location, out var combined) ? combined : null;
    }

    /// <summary>
    /// Reads at most <paramref name="maxBytes"/>, counting as it goes.
    ///
    /// Content-Length is not consulted. It is a claim by the remote server, and a server that wants
    /// to exhaust this process just understates it - or omits it, which chunked responses do
    /// legitimately anyway.
    /// </summary>
    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(
        HttpResponseMessage response, long maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        var buffer = new byte[16 * 1024];
        using var collected = new MemoryStream();
        var truncated = false;

        while (collected.Length < maxBytes)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            var room = (int)Math.Min(read, maxBytes - collected.Length);
            collected.Write(buffer, 0, room);

            if (room < read)
            {
                truncated = true;
                break;
            }
        }

        // The declared charset is used when present and sane, falling back to UTF-8. A page that
        // lies about its encoding produces mojibake, not a failure - unreadable text from one
        // source should not end a research run.
        var encoding = ResolveEncoding(response.Content.Headers.ContentType?.CharSet);

        return (encoding.GetString(collected.ToArray()), truncated);
    }

    private static System.Text.Encoding ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return System.Text.Encoding.UTF8;
        }

        try
        {
            return System.Text.Encoding.GetEncoding(charset.Trim('"', '\''));
        }
        catch (ArgumentException)
        {
            return System.Text.Encoding.UTF8;
        }
    }

    public void Dispose() => _client.Dispose();
}

/// <summary>
/// Thrown from the connect callback, which runs inside the HTTP stack where a Result cannot be
/// returned. Caught in <see cref="SafeHttpFetcher.FetchAsync"/> and turned back into one.
/// </summary>
public sealed class OutboundBlockedException : Exception
{
    public OutboundBlockedException(string message) : base(message)
    {
    }
}
