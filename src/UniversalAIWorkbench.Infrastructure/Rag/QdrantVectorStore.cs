using Microsoft.Extensions.Logging;
using Qdrant.Client;
using Qdrant.Client.Grpc;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Domain.Entities;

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
        // AllowedRoles is indexed as a keyword: Qdrant matches a keyword condition against any
        // element of an array payload, which is exactly the "does this caller hold one of these
        // roles" question.
        foreach (var field in new[]
                 {
                     PayloadKeys.TenantId, PayloadKeys.EmbeddingVersion, PayloadKeys.AllowedRoles
                 })
        {
            await _client.CreatePayloadIndexAsync(
                CollectionName, field, PayloadSchemaType.Keyword,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        await _client.CreatePayloadIndexAsync(
            CollectionName, PayloadKeys.IsCurrent, PayloadSchemaType.Bool,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        await _client.CreatePayloadIndexAsync(
            CollectionName, PayloadKeys.Visibility, PayloadSchemaType.Integer,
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
            point.Payload[PayloadKeys.Visibility] = (int)chunk.Visibility;

            // Written even when empty, so a restricted document with no roles has an array that
            // matches nothing rather than a missing key that a future filter might read as absent.
            point.Payload[PayloadKeys.AllowedRoles] = chunk.AllowedRoles.ToArray();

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

    public async Task UpdateDocumentAccessAsync(
        string tenantId,
        Guid documentId,
        DocumentVisibility visibility,
        IReadOnlyList<string> allowedRoles,
        CancellationToken cancellationToken)
    {
        // Every version's chunks, not just the current one. A superseded version is still indexed
        // until it is deleted, and leaving its old rules in place would let a narrowed document
        // keep answering through its own history.
        var filter = new Filter();
        filter.Must.Add(Match(PayloadKeys.TenantId, tenantId));
        filter.Must.Add(Match(PayloadKeys.DocumentId, documentId.ToString()));

        var payload = new Dictionary<string, Value>
        {
            [PayloadKeys.Visibility] = (int)visibility,
            [PayloadKeys.AllowedRoles] = allowedRoles.ToArray()
        };

        await _client.SetPayloadAsync(
            CollectionName, payload, filter, cancellationToken: cancellationToken)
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

        filter.Must.Add(AccessCondition(query.CallerRoles));

        return filter;
    }

    /// <summary>
    /// The access rule, as a server-side condition: visible to the whole tenant, OR restricted to
    /// a role this caller holds.
    ///
    /// Inside the query rather than after it. Post-filtering would spend the caller's top-K budget
    /// on chunks they may not read - degrading their own results - and would leak the existence of
    /// a restricted document through how many results came back.
    ///
    /// A caller with no roles therefore matches only tenant-visible documents, which is the safe
    /// reading and needs no special case.
    /// </summary>
    private static Condition AccessCondition(IReadOnlySet<string> callerRoles)
    {
        var anyOf = new Filter();

        anyOf.Should.Add(new Condition
        {
            Field = new FieldCondition
            {
                Key = PayloadKeys.Visibility,
                Match = new Match { Integer = (int)DocumentVisibility.Tenant }
            }
        });

        // Chunks indexed before access control existed carry no visibility payload at all. Without
        // this they would match neither branch and every previously indexed document would vanish
        // from search on upgrade - a silent, total outage of the knowledge base.
        //
        // Treating a missing value as tenant-visible is the same answer the database migration
        // gives existing rows, and it is not fail-open in any meaningful sense: those documents
        // were readable by the whole tenant before, because nothing else was possible. Every chunk
        // written since always carries the key.
        anyOf.Should.Add(new Condition
        {
            IsEmpty = new IsEmptyCondition { Key = PayloadKeys.Visibility }
        });

        // Qdrant matches a keyword against an array payload if any element matches, so one
        // condition per role is enough - no need to expand the document's roles here.
        foreach (var role in callerRoles)
        {
            anyOf.Should.Add(Match(PayloadKeys.AllowedRoles, role));
        }

        return new Condition { Filter = anyOf };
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
            Visibility = payload.TryGetValue(PayloadKeys.Visibility, out var visibility)
                ? (DocumentVisibility)visibility.IntegerValue
                : DocumentVisibility.Tenant,
            AllowedRoles = payload.TryGetValue(PayloadKeys.AllowedRoles, out var roles)
                ? roles.ListValue.Values.Select(value => value.StringValue).ToList()
                : [],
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
    public const string Visibility = "visibility";
    public const string AllowedRoles = "allowed_roles";
    public const string SourceUri = "source_uri";
}
