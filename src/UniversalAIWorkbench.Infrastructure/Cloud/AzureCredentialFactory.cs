using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Logging;

// Named Cloud rather than Azure. A namespace called Azure shadows the SDK's own root
// namespace inside every file that sits in it, so "Azure.Core" resolves ambiguously and the
// compiler reports a type existing in two assemblies. The folder name is not worth that.
namespace UniversalAIWorkbench.Infrastructure.Cloud;

/// <summary>
/// Builds the credential every Azure client uses.
///
/// One factory rather than each adapter constructing its own, for a reason that only shows up
/// under load: <c>DefaultAzureCredential</c> caches tokens per instance, so several instances mean
/// several token caches and several trips to the identity endpoint for the same token. Sharing one
/// also means there is a single place to see which identity the application runs as.
///
/// Managed identity is the intended path in every deployed environment. It is the only arrangement
/// where there is no secret to rotate, leak, or commit - the platform hands the process a token
/// because of what it is, not because of what it knows.
/// </summary>
public sealed class AzureCredentialFactory
{
    private readonly Lazy<TokenCredential> _credential;
    private readonly ILogger<AzureCredentialFactory> _logger;

    public AzureCredentialFactory(ILogger<AzureCredentialFactory> logger)
    {
        _logger = logger;

        // Lazy so a local deployment that never touches Azure does not construct a credential
        // chain, and does not probe an IMDS endpoint that is not there.
        _credential = new Lazy<TokenCredential>(Build, isThreadSafe: true);
    }

    public TokenCredential Create() => _credential.Value;

    private TokenCredential Build()
    {
        var options = new DefaultAzureCredentialOptions
        {
            // The interactive sources are off. A server process must never sit waiting on a device
            // code prompt nobody is watching: the failure mode is a request that hangs rather than
            // one that fails, which is far harder to diagnose and impossible to alert on.
            ExcludeInteractiveBrowserCredential = true,

            // Left enabled, so a developer signed in with `az login` can run against real services
            // without a key. It is skipped quickly when the CLI is absent.
            ExcludeAzureCliCredential = false
        };

        _logger.LogInformation(
            "Using DefaultAzureCredential (managed identity, environment, or developer sign-in).");

        return new DefaultAzureCredential(options);
    }
}
