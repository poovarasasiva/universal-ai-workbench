using Microsoft.Extensions.Logging;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using UniversalAIWorkbench.Application.Rag;

namespace UniversalAIWorkbench.Infrastructure.Rag;

/// <summary>
/// Qdrant implementation of <see cref="IVectorStore"/>.
///
/// All Qdrant-specific types stay inside this class. Nothing above it knows what a payload, a
/// point id or a gRPC filter is, which is what keeps the "swap the vector store" claim honest.
///
/// The security-critical detail is that tenant, embedding version and current-version constraints
/// are pushed into the Qdrant filter rather than applied to the results afterwards. Post-filtering
/// would let another tenant's chunks consume the top-K budget, degrading results for the caller
/// and leaving isolation dependent on client-side code that is easy to forget.
/// </summary>
public sealed class QdrantVectorStore : IVectorStore
{
    public const string CollectionName = "workbench_chunks";

    private readonly QdrantClient _client;
    private readonly ILogger<QdrantVectorStore> _logger;

    public QdrantVectorStore(QdrantClient client, ILogger<QdrantVectorStore> logger)
    {
        _client = client;
        _logger = logger;
    }

    public async Task EnsureCollectionAsync(int dimensions, CancellationToken cancellationToken)
    {
        if (await _client.CollectionExistsAsync(CollectionName, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        _logger.LogInformation(
            "Creating Qdrant collection {Collection} with {Dimensions} dimensions.",
            CollectionName, dimensions);

        await _client.CreateCollectionAsync(
            CollectionName,
            new VectorParams { Size = (ulong)dimensions, Distance = Distance.Cosine },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // Payload indexes on the fields every query filters by. Without them Qdrant scans the
        // payload for each filtered search, which turns tenant isolation into a latency cost.
        foreach (var field in new[] { PayloadKeys.TenantId, PayloadKeys.EmbeddingVersion })
        {
            await _client.CreatePayloadIndexAsync(
                CollectionName, field, PayloadSchemaType.Keyword,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        await _client.CreatePayloadIndexAsync(
            CollectionName, PayloadKeys.IsCurrent, PayloadSchemaType.Bool,
            cancellationToken: cancellationToken).ConfigureAwait(false);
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

        var points = new List<PointStruct>(chunks.Count);

        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = chunks[index];

            var point = new PointStruct
            {
                Id = new PointId { Uuid = chunk.Id },
                Vectors = embeddings[index].ToArray()
            };

            point.Payload[PayloadKeys.TenantId] = chunk.TenantId;
            point.Payload[PayloadKeys.DocumentId] = chunk.DocumentId.ToString();
            point.Payload[PayloadKeys.DocumentName] = chunk.DocumentName;
            point.Payload[PayloadKeys.DocumentVersion] = chunk.DocumentVersion;
            point.Payload[PayloadKeys.EmbeddingVersion] = chunk.EmbeddingVersion;
            point.Payload[PayloadKeys.Sequence] = chunk.Sequence;
            point.Payload[PayloadKeys.Content] = chunk.Content;
            point.Payload[PayloadKeys.IsCurrent] = chunk.IsCurrent;

            if (chunk.SourceUri is not null)
            {
                point.Payload[PayloadKeys.SourceUri] = chunk.SourceUri;
            }

            points.Add(point);
        }

        await _client.UpsertAsync(CollectionName, points, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        RetrievalQuery query,
        CancellationToken cancellationToken)
    {
        var filter = BuildFilter(query);

        var results = await _client.QueryAsync(
            CollectionName,
            query: queryEmbedding.ToArray(),
            filter: filter,
            limit: (ulong)query.CandidateCount,
            payloadSelector: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return results.Select(ToHit).ToList();
    }

    public async Task DeleteDocumentVersionAsync(
        string tenantId, Guid documentId, int version, CancellationToken cancellationToken)
    {
        var filter = new Filter();
        filter.Must.Add(Match(PayloadKeys.TenantId, tenantId));
        filter.Must.Add(Match(PayloadKeys.DocumentId, documentId.ToString()));
        filter.Must.Add(new Condition
        {
            Field = new FieldCondition
            {
                Key = PayloadKeys.DocumentVersion,
                Match = new Match { Integer = version }
            }
        });

        await _client.DeleteAsync(CollectionName, filter, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    private static Filter BuildFilter(RetrievalQuery query)
    {
        var filter = new Filter();

        // Non-negotiable constraints, applied server side on every search.
        filter.Must.Add(Match(PayloadKeys.TenantId, query.TenantId));
        filter.Must.Add(Match(PayloadKeys.EmbeddingVersion, query.EmbeddingVersion));

        if (query.CurrentVersionsOnly)
        {
            filter.Must.Add(new Condition
            {
                Field = new FieldCondition
                {
                    Key = PayloadKeys.IsCurrent,
                    Match = new Match { Boolean = true }
                }
            });
        }

        if (query.DocumentIds is { Count: > 0 })
        {
            var anyOf = new Filter();
            foreach (var documentId in query.DocumentIds)
            {
                anyOf.Should.Add(Match(PayloadKeys.DocumentId, documentId.ToString()));
            }

            filter.Must.Add(new Condition { Filter = anyOf });
        }

        return filter;
    }

    private static Condition Match(string key, string value) => new()
    {
        Field = new FieldCondition { Key = key, Match = new Match { Keyword = value } }
    };

    private static SearchHit ToHit(ScoredPoint point)
    {
        var payload = point.Payload;

        var chunk = new DocumentChunk
        {
            Id = point.Id.Uuid,
            TenantId = payload[PayloadKeys.TenantId].StringValue,
            DocumentId = Guid.Parse(payload[PayloadKeys.DocumentId].StringValue),
            DocumentName = payload[PayloadKeys.DocumentName].StringValue,
            DocumentVersion = (int)payload[PayloadKeys.DocumentVersion].IntegerValue,
            EmbeddingVersion = payload[PayloadKeys.EmbeddingVersion].StringValue,
            Sequence = (int)payload[PayloadKeys.Sequence].IntegerValue,
            Content = payload[PayloadKeys.Content].StringValue,
            IsCurrent = payload[PayloadKeys.IsCurrent].BoolValue,
            SourceUri = payload.TryGetValue(PayloadKeys.SourceUri, out var uri) ? uri.StringValue : null
        };

        // Cosine similarity in Qdrant is already in [-1,1]; clamping to [0,1] keeps the score
        // comparable to the configured threshold without pretending a negative match is useful.
        return new SearchHit(chunk, Math.Clamp(point.Score, 0.0, 1.0));
    }
}

internal static class PayloadKeys
{
    public const string TenantId = "tenant_id";
    public const string DocumentId = "document_id";
    public const string DocumentName = "document_name";
    public const string DocumentVersion = "document_version";
    public const string EmbeddingVersion = "embedding_version";
    public const string Sequence = "sequence";
    public const string Content = "content";
    public const string IsCurrent = "is_current";
    public const string SourceUri = "source_uri";
}
