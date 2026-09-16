using FluentAssertions;
using UniversalAIWorkbench.Application.Configuration;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Mcp;

/// <summary>
/// Credentials for outbound MCP.
///
/// Until these existed the platform called every external server anonymously, which is correct for
/// a local one and means anything requiring authentication simply could not be used.
/// </summary>
public class McpCredentialTests
{
    [Fact]
    public void AServerWithNoCredentialsIsCalledAnonymously()
    {
        // The default, and the laptop case. Inventing a credential would be worse than sending
        // none: the request would fail in a way that looks like a server problem.
        var server = Server();

        server.ApiKey.Should().BeNull();
        server.OAuth.Should().BeNull();
    }

    [Fact]
    public void TheDefaultHeaderIsAuthorization()
    {
        Server().ApiKeyHeader.Should().Be("Authorization");
    }

    [Fact]
    public void OAuthCountsAsConfiguredOnlyWhenBothHalvesArePresent()
    {
        // A client id with no secret is a half-filled configuration, and treating it as configured
        // would send an unauthenticated OAuth attempt that fails obscurely at connection time
        // rather than obviously at startup.
        new McpOAuthOptions { ClientId = "id" }.IsConfigured.Should().BeFalse();
        new McpOAuthOptions { ClientSecret = "secret" }.IsConfigured.Should().BeFalse();

        new McpOAuthOptions { ClientId = "id", ClientSecret = "secret" }
            .IsConfigured.Should().BeTrue();
    }

    [Fact]
    public void AWhitespaceSecretIsNotACredential()
    {
        // Configuration systems produce empty strings where a value is missing, and an empty
        // secret that counted as configured would be an authentication attempt guaranteed to fail.
        new McpOAuthOptions { ClientId = "id", ClientSecret = "   " }
            .IsConfigured.Should().BeFalse();
    }

    [Fact]
    public void ScopesAreOptional()
    {
        // Empty means "whatever the server grants by default", which is what most servers expect.
        // Sending an empty scope list is not the same as sending none.
        Server().OAuth.Should().BeNull();
        new McpOAuthOptions { ClientId = "id", ClientSecret = "s" }.Scopes.Should().BeEmpty();
    }

    private static McpServerOptions Server() => new()
    {
        Name = "local",
        Endpoint = new Uri("http://localhost:9000")
    };
}
