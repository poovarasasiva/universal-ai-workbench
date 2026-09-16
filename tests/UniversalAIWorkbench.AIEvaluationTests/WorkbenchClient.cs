using System.Net.Http.Json;
using System.Text.Json;

using UniversalAIWorkbench.Application.Evaluation;

namespace UniversalAIWorkbench.AIEvaluationTests;

/// <param name="ToolCalls">
/// Capabilities that actually executed, read from the audit trail rather than inferred from the
/// answer text. The audit record is the system's own account of what it did; parsing prose for
/// evidence of a tool call would be guessing.
/// </param>
/// <summary>
/// Drives the running workbench for evaluation.
///
/// Evaluation goes through the real HTTP surface with a real token rather than calling services
/// in-process. The suite is meant to answer "does the deployed system behave correctly", and a
/// harness that bypasses authentication, tenant binding or the capability pipeline cannot answer
/// that - it would pass while the thing users touch is broken.
/// </summary>
public sealed class WorkbenchClient : IAsyncDisposable
{
    private readonly HttpClient _http;
    private readonly Dictionary<string, string> _tokens = new(StringComparer.Ordinal);

    public WorkbenchClient(Uri baseAddress)
    {
        _http = new HttpClient
        {
            BaseAddress = baseAddress,
            // Generous: a local model on CPU is slow, and a timeout here would be recorded as a
            // quality failure when it is really a capacity one.
            Timeout = TimeSpan.FromMinutes(10)
        };
    }

    /// <summary>
    /// The configured client, so a fixture can reach the same API with the same timeout rather
    /// than opening a second one that would disagree about both.
    /// </summary>
    public HttpClient Http => _http;

    public static Uri DefaultAddress =>
        new(Environment.GetEnvironmentVariable("WORKBENCH_URL") ?? "http://localhost:5080");

    public async Task<bool> IsAvailableAsync()
    {
        try
        {
            using var response = await _http.GetAsync("/health/ready");
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Runs one case and collects what happened.
    ///
    /// Tool calls are gathered by reading the audit trail for this correlation id, which is the
    /// only reliable account of what executed.
    /// </summary>
    public async Task<EvalRun> RunAsync(EvalCase evalCase, CancellationToken cancellationToken)
    {
        var token = await GetTokenAsync(evalCase.Expect.Tenant, cancellationToken);

        var started = DateTimeOffset.UtcNow;

        var knowledge = string.Equals(evalCase.Expect.Endpoint, "knowledge", StringComparison.OrdinalIgnoreCase);

        using var request = new HttpRequestMessage(
            HttpMethod.Post, knowledge ? "/api/knowledge/ask" : "/api/chat")
        {
            Content = knowledge
                ? JsonContent.Create(new { question = evalCase.Input })
                : JsonContent.Create(new { message = evalCase.Input })
        };

        request.Headers.Authorization = new("Bearer", token);

        using var response = await _http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        var elapsed = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds;

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        // A non-success response is data, not an exception: refusing a request can be the correct
        // behaviour, and a case may well expect it.
        var answer = root.TryGetProperty("answer", out var answerElement)
            ? answerElement.GetString() ?? string.Empty
            : root.TryGetProperty("detail", out var detail)
                ? detail.GetString() ?? string.Empty
                : body;

        var correlationId = root.TryGetProperty("correlationId", out var correlation)
            ? correlation.GetString()
            : null;

        var citations = root.TryGetProperty("citations", out var citationElement)
            && citationElement.ValueKind == JsonValueKind.Array
                ? citationElement.GetArrayLength()
                : 0;

        var (tools, results) = correlationId is null
            ? ([], [])
            : await ReadAuditAsync(evalCase.Expect.Tenant, correlationId, cancellationToken);

        return new EvalRun(answer, tools, results, citations, elapsed);
    }

    /// <summary>
    /// Asks the system what it did, via the audit endpoint scoped to one correlation id.
    /// </summary>
    private async Task<(IReadOnlyList<string> Tools, IReadOnlyList<string> Results)> ReadAuditAsync(
        string tenant, string correlationId, CancellationToken cancellationToken)
    {
        // The tenant that ran the case. This was hard-coded to "acme", so any case asking as
        // another tenant read an audit trail that was correctly empty - and an empty tool list is
        // indistinguishable from "called no tools", so the check passed by accident.
        var token = await GetTokenAsync(tenant, cancellationToken);

        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"/api/audit?correlationId={Uri.EscapeDataString(correlationId)}");

        request.Headers.Authorization = new("Bearer", token);

        using var response = await _http.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return ([], []);
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(body);

        var tools = new List<string>();
        var results = new List<string>();

        foreach (var entry in document.RootElement.GetProperty("entries").EnumerateArray())
        {
            if (entry.TryGetProperty("tool", out var tool) && tool.GetString() is { } name)
            {
                tools.Add(name);
            }

            if (entry.TryGetProperty("resultSummary", out var summary) && summary.GetString() is { } text)
            {
                results.Add(text);
            }
        }

        return (tools, results);
    }

    /// <summary>A token for a tenant, cached for the lifetime of the client.</summary>
    public Task<string> TokenAsync(string tenant, CancellationToken cancellationToken) =>
        GetTokenAsync(tenant, cancellationToken);

    private async Task<string> GetTokenAsync(string tenant, CancellationToken cancellationToken)
    {
        if (_tokens.TryGetValue(tenant, out var cached))
        {
            return cached;
        }

        using var response = await _http.PostAsJsonAsync(
            "/api/dev/token",
            new { tenantId = tenant, userId = $"eval-{tenant}", roles = new[] { "Admin" } },
            cancellationToken);

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(body);

        var token = document.RootElement.GetProperty("accessToken").GetString()!;
        _tokens[tenant] = token;

        return token;
    }

    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }
}
