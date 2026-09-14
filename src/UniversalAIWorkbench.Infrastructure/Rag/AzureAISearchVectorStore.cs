using Azure;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Search.Documents.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Infrastructure.Cloud;

namespace UniversalAIWorkbench.Infrastructure.Rag;

/// <summary>
/// Azure AI Search behind <c>IVectorStore</c>.
///
/// Answers exactly the question the Qdrant adapter answers - "give me the nearest chunks, filtered
/// by tenant and embedding version" - and nothing more. Lexical scoring and reciprocal-rank fusion
/// stay in the Retriever, over these candidates.
///
/// Azure AI Search can do hybrid search itself, and is deliberately not asked to. Its hybrid
/// results are scored by RRF, on a scale unrelated to cosine similarity, so switching provider
/// would silently change what the configured score threshold means - a retrieval quality change
/// arriving disguised as a configuration change. Two adapters that return the same kind of number
/// is worth more than using every feature of one of them.
///
/// Tenant isolation here is a filter, not a boundary. The boundary is that nothing constructs a
/// query without a tenant: <c>RetrievalQuery.TenantId</c> is required, and this filter is built
/// from it rather than from anything a caller passes separately.
/// </summary>
public sealed class AzureAISearchVectorStore : IVectorStore
{
    /// <summary>
    /// Name of the vector profile in the index definition. An index created by an older version of
    /// this code carries the same name, so a schema change is visible as a create failure rather
    /// than as queries that quietly return nothing.
    /// </summary>
    private const string VectorProfile = "workbench-hnsw";

    private const string VectorAlgorithm = "workbench-hnsw-config";

    private readonly SearchIndexClient _indexClient;
    private readonly SearchClient _searchClient;
    private readonly AzureSearchOptions _options;
    private readonly ILogger<AzureAISearchVectorStore> _logger;

    public AzureAISearchVectorStore(
        IOptions<AzureOptions> options,
        AzureCredentialFactory credentials,
        ILogger<AzureAISearchVectorStore> logger)
    {
        _options = options.Value.Search;
        _logger = logger;

        if (string.IsNullOrWhiteSpace(_options.Endpoint))
        {
            // Thrown at construction, so a deployment configured to use Azure AI Search without an
            // endpoint fails to start rather than failing on the first question a user asks.
            throw new InvalidOperationException(
                "Azure:Search:Endpoint must be set when Rag:VectorStore is AzureAISearch.");
        }

        var endpoint = new Uri(_options.Endpoint);

        if (_options.UseManagedIdentity || string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            var credential = credentials.Create();
            _indexClient = new SearchIndexClient(endpoint, credential);
            _searchClient = new SearchClient(endpoint, _options.IndexName, credential);
        }
        else
        {
            var credential = new AzureKeyCredential(_options.ApiKey);
            _indexClient = new SearchIndexClient(endpoint, credential);
            _searchClient = new SearchClient(endpoint, _options.IndexName, credential);
        }
    }

    /// <summary>
    /// Creates the index if it is absent, and leaves it alone if it is present.
    ///
    /// Deliberately not an update. Changing a live index's fields in place is how a deployment ends
    /// up with documents written under two different schemas, and Azure AI Search rejects most
    /// field changes anyway. A schema change here means a new index name and a re-index, which is
    /// a decision an operator makes rather than something a startup path does to a production
    /// index on its own.
    /// </summary>
    public async Task EnsureCollectionAsync(int dimensions, CancellationToken cancellationToken)
    {
        try
        {
            await _indexClient.GetIndexAsync(_options.IndexName, cancellationToken).ConfigureAwait(false);
            return;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Absent, so create it below. Any other failure is a real one and propagates.
        }

        _logger.LogInformation(
            "Creating Azure AI Search index {IndexName} with {Dimensions}-dimensional vectors.",
            _options.IndexName, dimensions);

        var index = new SearchIndex(_options.IndexName)
        {
            Fields =
            {
                new SimpleField(nameof(ChunkDocument.Id), SearchFieldDataType.String) { IsKey = true },

                // Filterable, because every query is scoped by them. Not searchable: nobody
                // full-text searches a tenant id, and making it searchable would let a query term
                // match one.
                new SimpleField(nameof(ChunkDocument.TenantId), SearchFieldDataType.String)
                    { IsFilterable = true },
                new SimpleField(nameof(ChunkDocument.EmbeddingVersion), SearchFieldDataType.String)
                    { IsFilterable = true },
                new SimpleField(nameof(ChunkDocument.IsCurrent), SearchFieldDataType.Boolean)
                    { IsFilterable = true },
                new SimpleField(nameof(ChunkDocument.DocumentId), SearchFieldDataType.String)
                    { IsFilterable = true },
                new SimpleField(nameof(ChunkDocument.DocumentVersion), SearchFieldDataType.Int32)
                    { IsFilterable = true },

                // The access rules, filterable for the same reason tenant is: the check has to run
                // inside the query, not over its results.
                new SimpleField(nameof(ChunkDocument.Visibility), SearchFieldDataType.Int32)
                    { IsFilterable = true },
                new SimpleField(
                    nameof(ChunkDocument.AllowedRoles),
                    SearchFieldDataType.Collection(SearchFieldDataType.String))
                    { IsFilterable = true },

                new SimpleField(nameof(ChunkDocument.DocumentName), SearchFieldDataType.String),
                new SimpleField(nameof(ChunkDocument.Sequence), SearchFieldDataType.Int32),
                new SimpleField(nameof(ChunkDocument.SourceUri), SearchFieldDataType.String),

                // Retrievable rather than searchable: the lexical half of retrieval runs in the
                // Retriever over returned content, so the index does not need an analyzer for it.
                new SimpleField(nameof(ChunkDocument.Content), SearchFieldDataType.String),

                new VectorSearchField(
                    nameof(ChunkDocument.ContentVector), dimensions, VectorProfile)
            },
            VectorSearch = new VectorSearch
            {
                Profiles = { new VectorSearchProfile(VectorProfile, VectorAlgorithm) },
                Algorithms =
                {
                    // Cosine to match the Qdrant collection, so a score means the same thing on
                    // both providers and the configured threshold transfers.
                    new HnswAlgorithmConfiguration(VectorAlgorithm)
                    {
                        Parameters = new HnswParameters { Metric = VectorSearchAlgorithmMetric.Cosine }
                    }
                }
            }
        };

        await _indexClient.CreateIndexAsync(index, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpsertAsync(
        IReadOnlyList<DocumentChunk> chunks,
        IReadOnlyList<ReadOnlyMemory<float>> embeddings,
        CancellationToken cancellationToken)
    {
        if (chunks.Count != embeddings.Count)
        {
            throw new ArgumentException(
                "Each chunk must have exactly one embedding.", nameof(embeddings));
        }

        if (chunks.Count == 0)
        {
            return;
        }

        var documents = chunks
            .Select((chunk, index) => ChunkDocument.From(chunk, embeddings[index]))
            .ToList();

        // Batched, because the service rejects oversized requests and a large document produces
        // more chunks than one batch allows. 1000 is the service limit; 200 keeps each request
        // well inside the payload ceiling, which vectors reach long before the document count does.
        const int batchSize = 200;

        for (var offset = 0; offset < documents.Count; offset += batchSize)
        {
            var batch = documents.Skip(offset).Take(batchSize).ToList();

            // MergeOrUpload rather than Upload: chunk ids are deterministic per document version
            // and sequence, so re-indexing a version overwrites its own documents instead of
            // duplicating them.
            await _searchClient
                .MergeOrUploadDocumentsAsync(batch, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<Application.Rag.SearchHit>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        RetrievalQuery query,
        CancellationToken cancellationToken)
    {
        var options = new SearchOptions
        {
            Filter = BuildFilter(query),
            Size = query.CandidateCount,
            VectorSearch = new VectorSearchOptions
            {
                Queries =
                {
                    new VectorizedQuery(queryEmbedding)
                    {
                        KNearestNeighborsCount = query.CandidateCount,
                        Fields = { nameof(ChunkDocument.ContentVector) }
                    }
                }
            }
        };

        // The threshold is applied by the Retriever after fusion, not here, so this returns
        // everything the vector search found. Filtering early would remove candidates that lexical
        // scoring might have rescued - an exact phrase match with a mediocre vector score is
        // precisely the case hybrid retrieval exists for.
        var response = await _searchClient
            .SearchAsync<ChunkDocument>(searchText: null, options, cancellationToken)
            .ConfigureAwait(false);

        var hits = new List<Application.Rag.SearchHit>();

        await foreach (var result in response.Value.GetResultsAsync().ConfigureAwait(false))
        {
            if (result.Document is null)
            {
                continue;
            }

            // For a pure vector query the score is derived from cosine similarity and already sits
            // in (0,1]. It is clamped rather than trusted: the contract promises [0,1], and a
            // score arriving outside it would silently change what every threshold means.
            hits.Add(new Application.Rag.SearchHit(
                result.Document.ToChunk(),
                Math.Clamp(result.Score ?? 0, 0, 1)));
        }

        return hits;
    }

    /// <summary>
    /// Rewrites the access rules on every chunk of a document.
    ///
    /// Azure AI Search has no update-by-query, so this reads the keys and merges. Two round trips
    /// where Qdrant needs one - a real difference between the adapters, and not one the port can
    /// pretend away.
    ///
    /// Every version, not just the current one: a superseded version stays indexed until it is
    /// deleted, and leaving its old rules in place would let a narrowed document keep answering
    /// through its own history.
    /// </summary>
    public async Task UpdateDocumentAccessAsync(
        string tenantId,
        Guid documentId,
        DocumentVisibility visibility,
        IReadOnlyList<string> allowedRoles,
        CancellationToken cancellationToken)
    {
        var filter =
            $"{nameof(ChunkDocument.TenantId)} eq '{Escape(tenantId)}' and "
            + $"{nameof(ChunkDocument.DocumentId)} eq '{documentId:N}'";

        var response = await _searchClient
            .SearchAsync<ChunkDocument>(
                searchText: null,
                new SearchOptions
                {
                    Filter = filter,
                    Size = 1000,
                    Select = { nameof(ChunkDocument.Id) }
                },
                cancellationToken)
            .ConfigureAwait(false);

        var updates = new List<ChunkDocument>();

        await foreach (var result in response.Value.GetResultsAsync().ConfigureAwait(false))
        {
            if (result.Document?.Id is { Length: > 0 } id)
            {
                updates.Add(new ChunkDocument
                {
                    Id = id,
                    Visibility = (int)visibility,
                    AllowedRoles = allowedRoles
                });
            }
        }

        if (updates.Count == 0)
        {
            return;
        }

        // Merge rather than upload: these partial documents carry only the access fields, and an
        // upload would blank everything else including the vector.
        await _searchClient
            .MergeDocumentsAsync(updates, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Removes every chunk of one document version.
    ///
    /// Azure AI Search has no delete-by-query, so this reads the keys first and then deletes them.
    /// Two round trips where Qdrant needs one, which is a real difference between the adapters and
    /// not one the port can hide.
    /// </summary>
    public async Task DeleteDocumentVersionAsync(
        string tenantId, Guid documentId, int version, CancellationToken cancellationToken)
    {
        var filter =
            $"{nameof(ChunkDocument.TenantId)} eq '{Escape(tenantId)}' and "
            + $"{nameof(ChunkDocument.DocumentId)} eq '{documentId:N}' and "
            + $"{nameof(ChunkDocument.DocumentVersion)} eq {version}";

        var keys = new List<string>();

        var response = await _searchClient
            .SearchAsync<ChunkDocument>(
                searchText: null,
                new SearchOptions
                {
                    Filter = filter,
                    Size = 1000,
                    Select = { nameof(ChunkDocument.Id) }
                },
                cancellationToken)
            .ConfigureAwait(false);

        await foreach (var result in response.Value.GetResultsAsync().ConfigureAwait(false))
        {
            if (result.Document?.Id is { Length: > 0 } id)
            {
                keys.Add(id);
            }
        }

        if (keys.Count == 0)
        {
            return;
        }

        await _searchClient
            .DeleteDocumentsAsync(nameof(ChunkDocument.Id), keys, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "Deleted {Count} chunk(s) for document {DocumentId} version {Version}.",
            keys.Count, documentId, version);
    }

    private static string BuildFilter(RetrievalQuery query)
    {
        var clauses = new List<string>
        {
            $"{nameof(ChunkDocument.TenantId)} eq '{Escape(query.TenantId)}'",

            // Vectors from different embedding models are not comparable, so mixing them would
            // return nonsense ranked confidently.
            $"{nameof(ChunkDocument.EmbeddingVersion)} eq '{Escape(query.EmbeddingVersion)}'"
        };

        if (query.CurrentVersionsOnly)
        {
            clauses.Add($"{nameof(ChunkDocument.IsCurrent)} eq true");
        }

        // Visible to the whole tenant, or restricted to a role this caller holds. Inside the query
        // rather than over its results: post-filtering would spend the caller's top-K budget on
        // chunks they may not read, and leak the existence of a restricted document through how
        // many results came back.
        var access = new List<string>
        {
            $"{nameof(ChunkDocument.Visibility)} eq {(int)DocumentVisibility.Tenant}"
        };

        foreach (var role in query.CallerRoles)
        {
            access.Add(
                $"{nameof(ChunkDocument.AllowedRoles)}/any(r: r eq '{Escape(role)}')");
        }

        clauses.Add($"({string.Join(" or ", access)})");

        return string.Join(" and ", clauses);
    }

    /// <summary>
    /// Escapes a value for an OData filter literal.
    ///
    /// Tenant and embedding version come from an authenticated token and from configuration rather
    /// than from user input, so this is not the control that stops injection - but a filter built
    /// by string concatenation gets escaping whether or not today's inputs need it, because the
    /// next value someone puts through here will not come with that guarantee.
    /// </summary>
    private static string Escape(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    /// <summary>
    /// The index document shape.
    ///
    /// Separate from <see cref="DocumentChunk"/> on purpose. The domain record is what the
    /// application reasons about; this is a storage schema, and letting one be the other means a
    /// harmless domain rename becomes a breaking index migration.
    /// </summary>
    private sealed class ChunkDocument
    {
        public string Id { get; set; } = string.Empty;

        public string TenantId { get; set; } = string.Empty;

        /// <summary>Stored as "N"-format text: Azure AI Search has no GUID field type.</summary>
        public string DocumentId { get; set; } = string.Empty;

        public string DocumentName { get; set; } = string.Empty;

        public int DocumentVersion { get; set; }

        public string EmbeddingVersion { get; set; } = string.Empty;

        public int Sequence { get; set; }

        public string Content { get; set; } = string.Empty;

        public bool IsCurrent { get; set; }

        public int Visibility { get; set; }

        public IReadOnlyList<string> AllowedRoles { get; set; } = [];

        public string? SourceUri { get; set; }

        public IReadOnlyList<float> ContentVector { get; set; } = [];

        public static ChunkDocument From(DocumentChunk chunk, ReadOnlyMemory<float> embedding) => new()
        {
            Id = chunk.Id,
            TenantId = chunk.TenantId,
            DocumentId = chunk.DocumentId.ToString("N"),
            DocumentName = chunk.DocumentName,
            DocumentVersion = chunk.DocumentVersion,
            EmbeddingVersion = chunk.EmbeddingVersion,
            Sequence = chunk.Sequence,
            Content = chunk.Content,
            IsCurrent = chunk.IsCurrent,
            Visibility = (int)chunk.Visibility,
            AllowedRoles = chunk.AllowedRoles,
            SourceUri = chunk.SourceUri,
            ContentVector = embedding.ToArray()
        };

        public DocumentChunk ToChunk() => new()
        {
            Id = Id,
            TenantId = TenantId,
            Visibility = (DocumentVisibility)Visibility,
            AllowedRoles = AllowedRoles,
            DocumentId = Guid.TryParseExact(DocumentId, "N", out var parsed) ? parsed : Guid.Empty,
            DocumentName = DocumentName,
            DocumentVersion = DocumentVersion,
            EmbeddingVersion = EmbeddingVersion,
            Sequence = Sequence,
            Content = Content,
            IsCurrent = IsCurrent,
            SourceUri = SourceUri
        };
    }
}
