using Azure;
using Azure.Search.Documents.Indexes;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Infrastructure.Cloud;

namespace UniversalAIWorkbench.Api.HealthChecks;

/// <summary>
/// Readiness probe for Azure AI Search, registered in place of the Qdrant one when that provider
/// is selected.
///
/// It exists because the Qdrant check cannot stand in for it: that check takes a QdrantClient,
/// which is not registered on a cloud deployment, so leaving it registered turns /health into an
/// unresolvable-service exception rather than a health report. That is precisely what happened the
/// first time this profile was started.
///
/// A missing index is reported Degraded rather than Unhealthy. The service is reachable and the
/// index is created on first ingest, so a fresh deployment that has indexed nothing yet is not
/// broken - and marking it Unhealthy would keep it out of a load balancer for a condition that
/// resolves itself.
/// </summary>
public sealed class AzureAISearchHealthCheck : IHealthCheck
{
    private readonly AzureSearchOptions _options;
    private readonly AzureCredentialFactory _credentials;

    public AzureAISearchHealthCheck(
        IOptions<AzureOptions> options, AzureCredentialFactory credentials)
    {
        _options = options.Value.Search;
        _credentials = credentials;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_options.Endpoint))
        {
            return HealthCheckResult.Unhealthy("Azure:Search:Endpoint is not configured.");
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));

            var client = _options.UseManagedIdentity || string.IsNullOrWhiteSpace(_options.ApiKey)
                ? new SearchIndexClient(new Uri(_options.Endpoint), _credentials.Create())
                : new SearchIndexClient(new Uri(_options.Endpoint), new AzureKeyCredential(_options.ApiKey));

            var index = await client.GetIndexAsync(_options.IndexName, timeout.Token);

            return HealthCheckResult.Healthy(
                $"Azure AI Search reachable (index '{index.Value.Name}').");
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return HealthCheckResult.Degraded(
                $"Azure AI Search is reachable but index '{_options.IndexName}' does not exist yet. "
                + "It is created on first ingest.");
        }
        catch (Exception ex)
        {
            // The message is the exception's, not the endpoint's. A health endpoint is often the
            // most freely readable thing a deployment exposes.
            return HealthCheckResult.Unhealthy("Azure AI Search is not reachable.", ex);
        }
    }
}
