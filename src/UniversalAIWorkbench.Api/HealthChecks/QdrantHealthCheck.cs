using Microsoft.Extensions.Diagnostics.HealthChecks;
using Qdrant.Client;

namespace UniversalAIWorkbench.Api.HealthChecks;

/// <summary>
/// Readiness probe for the vector store. Registered as ready-gating only when the RAG feature is
/// enabled: a deployment that does not use retrieval must not be reported unhealthy for a
/// dependency it never calls.
/// </summary>
public sealed class QdrantHealthCheck : IHealthCheck
{
    private readonly QdrantClient _client;

    public QdrantHealthCheck(QdrantClient client) => _client = client;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));

            var collections = await _client.ListCollectionsAsync(timeout.Token);
            return HealthCheckResult.Healthy($"Qdrant reachable ({collections.Count} collection(s)).");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Qdrant is not reachable.", ex);
        }
    }
}
