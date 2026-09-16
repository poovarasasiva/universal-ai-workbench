using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace UniversalAIWorkbench.AIEvaluationTests;

/// <summary>
/// The documents the retrieval evals are scored against, and the tenants they live in.
///
/// The evals used to run against whatever happened to be in the <c>acme</c> tenant of the local
/// stack. That made the recorded baseline unreproducible: it measured the dataset, the model, and
/// every document anybody had uploaded while testing something else. It did not fail loudly - it
/// drifted. The rag score fell from 87.5% to 56% after a session of manual verification left five
/// scratch files in the corpus, and every symptom pointed at the model rather than at the corpus:
/// missing citations, a near-miss number, and two questions answered that should have been
/// declined, because filler text about "the agreed window" cleared the relevance threshold and
/// turned "no evidence" into "evidence that says nothing".
///
/// So the corpus is now part of the suite. Four small documents, in tenants used for nothing else,
/// uploaded by the test before it scores anything. A refusal case can then mean what it says: the
/// knowledge base really does not cover orbital lasers.
/// </summary>
public sealed class EvalCorpus(HttpClient http)
{
    /// <summary>The tenant the retrieval cases ask as.</summary>
    public const string Tenant = "evals";

    /// <summary>
    /// A second tenant holding none of the documents, for the cross-tenant case. It has to be a
    /// real tenant rather than an unused name: the case proves that isolation hides a document,
    /// which is only meaningful when the asking tenant exists and the document does too.
    /// </summary>
    public const string OtherTenant = "evals-other";

    /// <summary>Documents every eval tenant gets.</summary>
    private static readonly string[] Shared =
    [
        "authentication-policy.md",
        "order-fulfilment-policy.md",
        "incident-runbook.md"
    ];

    /// <summary>
    /// Confidential to <see cref="Tenant"/>. The cross-tenant case asks <see cref="OtherTenant"/>
    /// for the discount it contains and must get nothing.
    /// </summary>
    private const string Confidential = "pricing.md";

    public static string Directory => Path.Combine(AppContext.BaseDirectory, "evals", "corpus");

    /// <summary>
    /// Makes sure both tenants hold what they should, uploading only what is missing.
    ///
    /// Idempotent on purpose. Re-uploading on every run would add a version each time and make the
    /// corpus grow with the number of times somebody ran the suite, which is the drift this class
    /// exists to stop.
    /// </summary>
    public async Task EnsureAsync(Func<string, CancellationToken, Task<string>> token, CancellationToken cancellationToken)
    {
        await EnsureTenantAsync(Tenant, [.. Shared, Confidential], token, cancellationToken)
            .ConfigureAwait(false);

        await EnsureTenantAsync(OtherTenant, Shared, token, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task EnsureTenantAsync(
        string tenant,
        IReadOnlyList<string> files,
        Func<string, CancellationToken, Task<string>> token,
        CancellationToken cancellationToken)
    {
        var bearer = await token(tenant, cancellationToken).ConfigureAwait(false);
        var present = await ListAsync(bearer, cancellationToken).ConfigureAwait(false);

        foreach (var file in files)
        {
            var name = Path.GetFileNameWithoutExtension(file);

            if (present.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            await UploadAsync(bearer, file, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HashSet<string>> ListAsync(string bearer, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/documents");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var items = document.RootElement.TryGetProperty("documents", out var array)
            ? array
            : document.RootElement;

        if (items.ValueKind != JsonValueKind.Array)
        {
            return names;
        }

        foreach (var item in items.EnumerateArray())
        {
            if (item.TryGetProperty("name", out var name) && name.GetString() is { } text)
            {
                names.Add(text);
            }
        }

        return names;
    }

    private async Task UploadAsync(string bearer, string file, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Directory, file);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"The evaluation corpus is missing '{file}' at '{path}'. It lives in "
                + "tests/evals/corpus and is copied to the output directory; without it the "
                + "retrieval evals would score whatever else is in the tenant, which is the "
                + "problem this corpus exists to solve.", path);
        }

        using var content = new MultipartFormDataContent();
        using var bytes = new ByteArrayContent(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));

        bytes.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
        content.Add(bytes, "file", file);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/documents") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            throw new InvalidOperationException(
                $"Uploading '{file}' to the evaluation corpus failed with {(int)response.StatusCode}: {body}");
        }

        await WaitForIndexingAsync(bearer, Path.GetFileNameWithoutExtension(file), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until the document is indexed rather than merely accepted.
    ///
    /// Ingestion is asynchronous, and scoring retrieval against a corpus that is still embedding
    /// would produce a low score with no defect behind it - the exact false alarm that gets a
    /// suite muted.
    /// </summary>
    private async Task WaitForIndexingAsync(string bearer, string name, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddMinutes(5);

        while (DateTimeOffset.UtcNow < deadline)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/documents");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);

            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            using var document = JsonDocument.Parse(body);

            var items = document.RootElement.TryGetProperty("documents", out var array)
                ? array
                : document.RootElement;

            if (items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var matches = item.TryGetProperty("name", out var found)
                        && string.Equals(found.GetString(), name, StringComparison.OrdinalIgnoreCase);

                    var active = item.TryGetProperty("status", out var status)
                        && string.Equals(status.GetString(), "Active", StringComparison.OrdinalIgnoreCase);

                    if (matches && active)
                    {
                        return;
                    }
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"'{name}' was uploaded but never became Active. Scoring retrieval against a corpus "
            + "that is still indexing would report a quality failure that is really a timing one.");
    }
}
