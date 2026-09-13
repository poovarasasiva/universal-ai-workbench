using Azure.Extensions.AspNetCore.Configuration.Secrets;
using Azure.Identity;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Adds Key Vault as a configuration source, when one is configured.
///
/// A configuration source rather than a client the application calls, so no component needs to
/// know that a vault exists. <c>AI:AzureOpenAI:ApiKey</c> reads the same whether it came from Key
/// Vault, an environment variable, or user secrets on a laptop - which is what lets every
/// component be tested without a cloud dependency, and what keeps the cloud profile from being a
/// second code path.
///
/// Secret names map with "--" for ":", because ":" is not legal in a Key Vault secret name. So
/// <c>AI--AzureOpenAI--ApiKey</c> in the vault becomes <c>AI:AzureOpenAI:ApiKey</c> in
/// configuration.
/// </summary>
public static class AzureKeyVaultConfiguration
{
    public static void AddIfConfigured(
        IConfigurationManager configuration, IHostEnvironment environment)
    {
        var uri = configuration[
            $"{AzureOptions.SectionName}:{nameof(AzureOptions.KeyVault)}:{nameof(AzureKeyVaultOptions.Uri)}"];

        if (string.IsNullOrWhiteSpace(uri))
        {
            // The ordinary local case. No vault, no credential chain, no probing of an identity
            // endpoint that is not there.
            return;
        }

        if (!Uri.TryCreate(uri, UriKind.Absolute, out var vaultUri))
        {
            // Thrown rather than skipped. A malformed vault URI means the secrets this deployment
            // expects will be absent, and the failure that produces - an empty API key somewhere
            // far from here - is much harder to trace back than this sentence.
            throw new InvalidOperationException(
                $"Azure:KeyVault:Uri is set to '{uri}', which is not a valid absolute URI.");
        }

        var reloadMinutes = configuration.GetValue<int?>(
            $"{AzureOptions.SectionName}:{nameof(AzureOptions.KeyVault)}:"
            + $"{nameof(AzureKeyVaultOptions.ReloadIntervalMinutes)}");

        var options = new AzureKeyVaultConfigurationOptions
        {
            // A rotated secret should take effect without a deployment. Polling a vault is a billed
            // operation on a timer, so the interval is in minutes; null disables reloading, which
            // is the right choice where secrets only change during a release.
            ReloadInterval = reloadMinutes is { } minutes
                ? TimeSpan.FromMinutes(minutes)
                : null
        };

        // The same credential chain the Azure adapters use: managed identity in a deployment,
        // developer sign-in locally, and no interactive prompt anywhere - a server process must
        // never sit waiting on a device code nobody is watching.
        var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ExcludeInteractiveBrowserCredential = true
        });

        configuration.AddAzureKeyVault(vaultUri, credential, options);

        // The vault's host, never a secret name and never a value. A secret name is a small
        // disclosure on its own - it says what this deployment holds - and the values are the whole
        // point of the vault.
        Console.WriteLine(
            $"[startup] Key Vault configuration source added: {vaultUri.Host} "
            + $"(environment: {environment.EnvironmentName})");
    }
}
