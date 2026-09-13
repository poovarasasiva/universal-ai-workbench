using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Research;
using UniversalAIWorkbench.Infrastructure.Research;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Research;

/// <summary>
/// The fetcher, exercised against a real socket.
///
/// <see cref="OutboundUrlPolicyTests"/> proves what the policy decides; these prove the request
/// that actually happens is the one the policy permitted. That gap is where the interesting
/// bypasses live, and it cannot be checked without letting the HTTP stack run.
///
/// Nothing here reaches the internet. "localhost" is the whole point: it passes the hostname
/// allow-list, because a hostname is not an address, and it must still be refused when the socket
/// is opened. That is precisely the shape of a DNS rebinding attack - a permitted name resolving
/// somewhere private - reproduced without needing an attacker-controlled domain.
/// </summary>
public class SafeHttpFetcherTests
{
    private static SafeHttpFetcher Fetcher(params string[] allowedHosts) =>
        new(
            new StaticOptionsMonitor<ResearchOptions>(new ResearchOptions
            {
                FetchTimeoutSeconds = 5,
                MaxPageBytes = 100_000,
                MaxPageCharacters = 5_000,
                MaxRedirects = 2
            }),
            new OutboundUrlPolicy(allowedHosts),
            NullLogger<SafeHttpFetcher>.Instance);

    [Fact]
    public async Task RefusesAHostnameThatResolvesToLoopback()
    {
        // "localhost" is on the allow-list here, so the URL check passes: the host is permitted
        // and is not an address literal. Only the connect-time check can catch this, and it must.
        using var fetcher = Fetcher("localhost");

        var result = await fetcher.FetchAsync("http://localhost/", CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.address_not_allowed");
    }

    [Fact]
    public async Task RefusesTheCloudMetadataAddressAtTheUrlCheck()
    {
        // Allow-listed as a literal, which is the mistake this has to survive.
        using var fetcher = Fetcher("169.254.169.254");

        var result = await fetcher.FetchAsync("http://169.254.169.254/latest/meta-data/", CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.address_not_allowed");
    }

    [Fact]
    public async Task RefusesAHostThatWasNeverAllowed()
    {
        using var fetcher = Fetcher("example.com");

        var result = await fetcher.FetchAsync("https://elsewhere.invalid/", CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.host_not_allowed");
    }

    [Fact]
    public async Task RefusesEverythingWhenNoHostIsConfigured()
    {
        using var fetcher = Fetcher();

        var result = await fetcher.FetchAsync("https://example.com/", CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.disabled");
    }

    [Fact]
    public async Task RefusesANonHttpScheme()
    {
        using var fetcher = Fetcher("localhost");

        var result = await fetcher.FetchAsync("file:///etc/passwd", CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.scheme_not_allowed");
    }

    [Fact]
    public async Task DoesNotLeakTheInternalHostnameInTheErrorItReturns()
    {
        // A connection error names internal hostnames and addresses, which is the information an
        // SSRF probe is trying to collect. Returning it would make a blocked request informative.
        using var fetcher = Fetcher("localhost");

        var result = await fetcher.FetchAsync("http://localhost:8080/admin", CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Message.Should().NotContain("localhost");
        result.Error.Message.Should().NotContain("8080");
    }

    private sealed class StaticOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public StaticOptionsMonitor(T value) => CurrentValue = value;

        public T CurrentValue { get; }

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
