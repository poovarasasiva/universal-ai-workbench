using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.Api.HealthChecks;

/// <summary>
/// Readiness probe for the local model runtime. Only registered when Ollama is the active
/// provider - a cloud profile has no local runtime to check.
/// </summary>
public sealed class OllamaHealthCheck : IHealthCheck
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptions<AiOptions> _options;

    public OllamaHealthCheck(IHttpClientFactory httpClientFactory, IOptions<AiOptions> options)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var options = _options.Value;

        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.BaseAddress = options.Ollama.Endpoint;
            client.Timeout = TimeSpan.FromSeconds(5);

            using var response = await client.GetAsync("/api/tags", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return HealthCheckResult.Unhealthy($"Ollama returned {(int)response.StatusCode}.");
            }

            return HealthCheckResult.Healthy($"Ollama reachable at {options.Ollama.Endpoint}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The exception message is safe here (host/port only) and never carries credentials.
            return HealthCheckResult.Unhealthy("Ollama is not reachable.", ex);
        }
    }
}
