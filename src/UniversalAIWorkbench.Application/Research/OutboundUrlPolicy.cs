using System.Net;
using System.Net.Sockets;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Research;

/// <summary>
/// Decides whether the platform may make an outbound HTTP request to a given URL.
///
/// This is the server-side request forgery boundary, and it is the one place in the system where a
/// URL chosen by a model - or by a web page the model read - turns into a socket. The threat is not
/// that the model browses something embarrassing. It is that "fetch this URL" is a request to make
/// the server issue an authenticated-by-network-position request on the attacker's behalf:
/// http://169.254.169.254/ returns cloud credentials, http://localhost:5432/ probes the database,
/// and neither needs the response body to come back to be useful, because timing alone maps the
/// internal network.
///
/// Three layers, because each defeats an evasion the others do not:
///
///   1. Scheme, port and credential checks reject the URL shapes that are never legitimate here.
///   2. The host allow-list means a destination is something an operator chose, not something a
///      model or a web page picked. Empty means no outbound fetching at all, which is the default.
///   3. The address check rejects private, loopback, link-local and metadata ranges, so an
///      allow-listed hostname that resolves inward is still refused.
///
/// Layer 3 matters even with layer 2 in place: an attacker who can create a DNS record on any
/// allow-listed domain, or who controls a page that redirects, points a permitted name at
/// 127.0.0.1. This class is therefore called again on every redirect hop and again at connect
/// time, on the address actually being dialled.
/// </summary>
public sealed class OutboundUrlPolicy
{
    private readonly IReadOnlyList<string> _allowedHosts;

    /// <summary>
    /// Ports permitted when a URL names one explicitly.
    ///
    /// Restricted because an allow-listed host with an arbitrary port is a port scanner: the
    /// difference between a refused connection and a hung one is readable in the response time,
    /// whatever the body says.
    /// </summary>
    private static readonly int[] AllowedPorts = [80, 443, 8080, 8443];

    public OutboundUrlPolicy(IEnumerable<string> allowedHosts) =>
        _allowedHosts = allowedHosts
            .Select(host => host.Trim().TrimEnd('.').ToLowerInvariant())
            .Where(host => host.Length > 0)
            .ToList();

    /// <summary>True when any outbound fetching is configured at all.</summary>
    public bool IsEnabled => _allowedHosts.Count > 0;

    public IReadOnlyList<string> AllowedHosts => _allowedHosts;

    /// <summary>
    /// Validates a URL before a request is made. Returns the parsed URI so callers use the
    /// normalised form rather than re-parsing the string and possibly parsing it differently.
    /// </summary>
    public Result<Uri> Validate(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return Error.Validation("fetch.invalid_url", "That is not a valid absolute URL.");
        }

        var verdict = Validate(uri);

        return verdict.IsSuccess
            ? Result<Uri>.Success(uri)
            : Result<Uri>.Failure(verdict.Error!);
    }

    public Result Validate(Uri uri)
    {
        // Scheme first. file:, ftp:, gopher: and data: are the classic pivots - gopher in
        // particular can be shaped into arbitrary bytes on an arbitrary port, which turns a fetch
        // into a request against Redis or an SMTP server.
        if (uri.Scheme is not ("http" or "https"))
        {
            return Error.Validation(
                "fetch.scheme_not_allowed", $"The scheme '{uri.Scheme}' is not allowed. Use http or https.");
        }

        // http://allowed.example.com@10.0.0.1/ is a URL whose host is 10.0.0.1, and which a human
        // reading a log reads as allowed.example.com. Refused rather than parsed carefully.
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return Error.Validation(
                "fetch.credentials_in_url", "A URL carrying credentials is not allowed.");
        }

        if (!AllowedPorts.Contains(uri.Port))
        {
            return Error.Validation(
                "fetch.port_not_allowed", $"Port {uri.Port} is not allowed.");
        }

        if (!IsEnabled)
        {
            return Error.Validation(
                "fetch.disabled",
                "Outbound fetching is disabled. No hosts are configured in Security:AllowedOutboundHosts.");
        }

        var host = uri.Host.TrimEnd('.').ToLowerInvariant();

        if (!IsHostAllowed(host))
        {
            // The allow-list itself is not disclosed. It describes the deployment's outbound
            // posture, and a model that learns which hosts are reachable can be steered into
            // probing them.
            return Error.Validation(
                "fetch.host_not_allowed", $"'{uri.Host}' is not an allowed destination.");
        }

        // A URL naming an address literal skips DNS entirely, so it is checked here rather than
        // only at resolution time.
        if (IPAddress.TryParse(uri.Host, out var literal) && !IsPublicAddress(literal))
        {
            return Error.Validation(
                "fetch.address_not_allowed", "That address is not a permitted destination.");
        }

        return Result.Success();
    }

    /// <summary>
    /// Whether a resolved address may be connected to.
    ///
    /// Called at connect time on the address actually being dialled, which is the only check DNS
    /// rebinding cannot get around: validating a hostname and then letting the stack resolve it
    /// again leaves a window in which the second answer differs from the first.
    /// </summary>
    public static bool IsPublicAddress(IPAddress address)
    {
        // ::ffff:127.0.0.1 is loopback wearing an IPv6 coat. Unwrapped first so every check below
        // sees the address that traffic will actually reach.
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var octets = address.GetAddressBytes();

            return octets[0] switch
            {
                // "This network". 0.0.0.0 reaches localhost on Linux.
                0 => false,

                10 => false,

                // 100.64.0.0/10, carrier-grade NAT. Shared address space, not the public internet.
                100 when octets[1] >= 64 && octets[1] <= 127 => false,

                // 169.254.0.0/16, link-local - and 169.254.169.254, which is the cloud instance
                // metadata endpoint on AWS, Azure and GCP alike. This single range is the reason
                // SSRF is a credential-disclosure bug rather than a curiosity.
                169 when octets[1] == 254 => false,

                172 when octets[1] >= 16 && octets[1] <= 31 => false,

                192 when octets[1] == 168 => false,

                // 192.0.0.0/24 and 192.0.2.0/24 (TEST-NET-1), both reserved.
                192 when octets[1] == 0 && (octets[2] == 0 || octets[2] == 2) => false,

                // 198.18.0.0/15, benchmarking; 198.51.100.0/24, TEST-NET-2.
                198 when octets[1] is 18 or 19 => false,
                198 when octets[1] == 51 && octets[2] == 100 => false,

                // 203.0.113.0/24, TEST-NET-3.
                203 when octets[1] == 0 && octets[2] == 113 => false,

                // 224+ is multicast, reserved, and the 255.255.255.255 broadcast address.
                >= 224 => false,

                _ => true
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            {
                return false;
            }

            // fc00::/7, unique local addresses - the IPv6 equivalent of 10.0.0.0/8.
            var bytes = address.GetAddressBytes();
            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return false;
            }

            // :: (unspecified) behaves like 0.0.0.0.
            if (address.Equals(IPAddress.IPv6Any))
            {
                return false;
            }

            return true;
        }

        // Anything that is neither IPv4 nor IPv6 is not something to reason about optimistically.
        return false;
    }

    /// <summary>
    /// Exact match, or a subdomain when the entry is written "*.example.com".
    ///
    /// A bare entry does not implicitly cover subdomains. "example.com" allowing
    /// "evil.example.com" would mean allow-listing one page of a site that hosts user content
    /// silently allows every page on it.
    /// </summary>
    private bool IsHostAllowed(string host)
    {
        foreach (var allowed in _allowedHosts)
        {
            if (allowed.StartsWith("*.", StringComparison.Ordinal))
            {
                var suffix = allowed[1..];

                // The leading dot is part of the comparison, so "*.example.com" matches
                // "a.example.com" but not "notexample.com".
                if (host.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return true;
                }

                continue;
            }

            if (string.Equals(host, allowed, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
