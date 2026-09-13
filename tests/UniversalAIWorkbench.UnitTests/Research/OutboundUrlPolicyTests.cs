using System.Net;
using FluentAssertions;
using UniversalAIWorkbench.Application.Research;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Research;

/// <summary>
/// The server-side request forgery boundary. A URL reaching here was chosen by a model, or by a
/// web page a model read, so every case below is an input an attacker can actually supply.
/// </summary>
public class OutboundUrlPolicyTests
{
    private static OutboundUrlPolicy Policy(params string[] hosts) => new(hosts);

    private static OutboundUrlPolicy Permissive() =>
        Policy("example.com", "*.docs.example.com", "127.0.0.1", "localhost", "10.0.0.5");

    [Fact]
    public void BlocksEverythingWhenNoHostsAreConfigured()
    {
        // The default. Outbound fetching is off until an operator names somewhere to fetch from.
        var policy = Policy();

        policy.IsEnabled.Should().BeFalse();

        var result = policy.Validate("https://example.com/page");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.disabled");
    }

    [Fact]
    public void AllowsAnExactlyMatchedHost()
    {
        Policy("example.com").Validate("https://example.com/page").IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void MatchesTheHostCaseInsensitivelyAndIgnoresATrailingDot()
    {
        // "EXAMPLE.com." is the same host to DNS, and a policy that disagreed with DNS would be
        // bypassable by typing the name differently.
        Policy("example.com").Validate("https://EXAMPLE.com./page").IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void DoesNotLetABareEntryCoverItsSubdomains()
    {
        // Allow-listing one page of a site that hosts user content must not silently allow
        // attacker.example.com.
        var result = Policy("example.com").Validate("https://attacker.example.com/page");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.host_not_allowed");
    }

    [Fact]
    public void AllowsSubdomainsOnlyWhenTheEntryAsksForThem()
    {
        Policy("*.docs.example.com")
            .Validate("https://api.docs.example.com/page").IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void DoesNotLetAWildcardMatchASuffixThatIsNotASubdomain()
    {
        // "*.example.com" must not match "notexample.com". The leading dot is part of the compare.
        var result = Policy("*.example.com").Validate("https://notexample.com/page");

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void DoesNotTreatTheWildcardEntryAsMatchingTheBareDomain()
    {
        Policy("*.example.com").Validate("https://example.com/").IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/file")]
    [InlineData("data:text/html,hello")]
    // gopher can be shaped into arbitrary bytes on an arbitrary port, which turns a fetch into a
    // request against Redis or an SMTP server.
    [InlineData("gopher://example.com:6379/_SET%20key%20value")]
    public void RefusesEverySchemeButHttpAndHttps(string url)
    {
        var result = Permissive().Validate(url);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().BeOneOf("fetch.scheme_not_allowed", "fetch.invalid_url");
    }

    [Fact]
    public void RefusesAUrlThatCarriesCredentials()
    {
        // The host here is 10.0.0.1, but a human reading a log reads "example.com".
        var result = Permissive().Validate("https://example.com@10.0.0.1/");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.credentials_in_url");
    }

    [Fact]
    public void RefusesAnUnusualPortEvenOnAnAllowedHost()
    {
        // An allow-listed host with an arbitrary port is a port scanner: a refused connection and
        // a hung one are distinguishable by timing whatever the body says.
        var result = Permissive().Validate("https://example.com:6379/");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("fetch.port_not_allowed");
    }

    [Fact]
    public void RefusesAnInternalAddressEvenWhenItIsOnTheAllowList()
    {
        // Layer 3 over layer 2. An operator who allow-lists 127.0.0.1 by mistake, or a hostname
        // that resolves there, still does not get an internal request.
        foreach (var url in new[] { "http://127.0.0.1/", "http://10.0.0.5/" })
        {
            var result = Permissive().Validate(url);

            result.IsSuccess.Should().BeFalse(url);
            result.Error!.Code.Should().Be("fetch.address_not_allowed");
        }
    }

    [Fact]
    public void DoesNotLeakWhichHostsAreReachable()
    {
        // The allow-list describes the deployment's outbound posture. A model that learns which
        // hosts are reachable can be steered into probing them.
        var message = Policy("internal-wiki.corp", "example.com")
            .Validate("https://elsewhere.com/").Error!.Message;

        message.Should().NotContain("internal-wiki");
        message.Should().NotContain("example.com");
    }
}

/// <summary>
/// The address check, which is what DNS rebinding cannot get around. Called at connect time on the
/// address actually being dialled.
/// </summary>
public class PublicAddressTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("100.100.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    public void RefusesPrivateAndReservedIPv4(string address)
    {
        OutboundUrlPolicy.IsPublicAddress(IPAddress.Parse(address)).Should().BeFalse();
    }

    [Fact]
    public void RefusesTheCloudMetadataEndpoint()
    {
        // The single range that makes SSRF a credential-disclosure bug rather than a curiosity:
        // 169.254.169.254 returns instance credentials on AWS, Azure and GCP alike.
        OutboundUrlPolicy.IsPublicAddress(IPAddress.Parse("169.254.169.254")).Should().BeFalse();
        OutboundUrlPolicy.IsPublicAddress(IPAddress.Parse("169.254.0.1")).Should().BeFalse();
    }

    [Fact]
    public void RefusesLoopbackWearingAnIPv6Coat()
    {
        // ::ffff:127.0.0.1 reaches exactly the same place as 127.0.0.1, and a check that only
        // looked at the IPv6 ranges would pass it.
        OutboundUrlPolicy.IsPublicAddress(IPAddress.Parse("::ffff:127.0.0.1")).Should().BeFalse();
        OutboundUrlPolicy.IsPublicAddress(IPAddress.Parse("::ffff:10.0.0.1")).Should().BeFalse();
    }

    [Theory]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("ff02::1")]
    public void RefusesPrivateAndReservedIPv6(string address)
    {
        OutboundUrlPolicy.IsPublicAddress(IPAddress.Parse(address)).Should().BeFalse();
    }

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946")]
    public void AllowsOrdinaryPublicAddresses(string address)
    {
        // The bounds either side of a blocked range matter as much as the range: 172.32.0.1 sits
        // just past 172.16.0.0/12 and is ordinary public space.
        OutboundUrlPolicy.IsPublicAddress(IPAddress.Parse(address)).Should().BeTrue();
    }
}
