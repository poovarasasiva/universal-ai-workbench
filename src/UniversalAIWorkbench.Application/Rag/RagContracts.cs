using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Application.Rag;

/// <summary>
/// One indexed chunk together with everything needed to filter it at query time and to cite it in
/// an answer.
///
/// The filter fields are stored on the chunk rather than looked up later because retrieval has to
/// exclude wrong-tenant and superseded content inside the vector query itself. Filtering after
/// retrieval would mean a tenant shares its top-K budget with documents it may not see, quietly
/// degrading its own results.
/// </summary>
public sealed record DocumentChunk
{
    public required string Id { get; init; }

    public required string TenantId { get; init; }

    public required Guid DocumentId { get; init; }

    public required string DocumentName { get; init; }

    /// <summary>Version this chunk came from. Carried into the citation so a claim is traceable.</summary>
    public required int DocumentVersion { get; init; }

    /// <summary>
    /// Embedding model version that produced the vector. Vectors from different models are not
    /// comparable, so a query must never mix them.
    /// </summary>
    public required string EmbeddingVersion { get; init; }

    /// <summary>Ordinal position within the document, used to present results in reading order.</summary>
    public required int Sequence { get; init; }

    public required string Content { get; init; }

    /// <summary>False once a newer version supersedes it. Excluded from retrieval by default.</summary>
    public bool IsCurrent { get; init; } = true;

    /// <summary>
    /// The document's visibility, denormalised onto every chunk.
    ///
    /// Copied here rather than joined at query time because the filter has to run inside the
    /// vector search. A vector store cannot join to the documents table, and filtering after
    /// retrieval would mean a caller spends their top-K budget on chunks they may not read -
    /// quietly degrading their own results, and leaking the existence of the document through
    /// how many results came back.
    /// </summary>
    public DocumentVisibility Visibility { get; init; } = DocumentVisibility.Tenant;

    /// <summary>Roles permitted to retrieve this chunk when restricted. Empty when visible to the tenant.</summary>
    public IReadOnlyList<string> AllowedRoles { get; init; } = [];

    public string? SourceUri { get; init; }
}

/// <param name="Score">Normalised relevance in [0,1]. Comparable only within one search.</param>
public sealed record SearchHit(DocumentChunk Chunk, double Score);

/// <summary>
/// Query-time constraints. Tenant is required rather than optional: an overload that could omit it
/// would eventually be called without it.
/// </summary>
public sealed record RetrievalQuery
{
    public required string TenantId { get; init; }

    public required string Text { get; init; }

    /// <summary>Only vectors from this embedding version are considered.</summary>
    public required string EmbeddingVersion { get; init; }

    public int TopK { get; init; } = 5;

    /// <summary>Candidates fetched before reranking. Larger widens recall at the cost of latency.</summary>
    public int CandidateCount { get; init; } = 30;

    public double ScoreThreshold { get; init; } = 0.35;

    /// <summary>When false, superseded document versions are searchable too - for explicit history questions.</summary>
    public bool CurrentVersionsOnly { get; init; } = true;

    public IReadOnlyCollection<Guid>? DocumentIds { get; init; }

    /// <summary>
    /// The caller's roles, used to filter restricted documents inside the search.
    ///
    /// Required rather than optional. An overload that could omit it would eventually be called
    /// without it, and the failure mode of forgetting is that restricted documents become readable
    /// by everyone - silently, and only in production where the restricted documents exist.
    /// </summary>
    public required IReadOnlySet<string> CallerRoles { get; init; }
}

/// <summary>
/// Vector storage port. Deliberately small: the surface the platform needs is upsert, search and
/// delete, and keeping it that narrow is what makes swapping Qdrant for Azure AI Search or
/// pgvector a contained change.
/// </summary>
public interface IVectorStore
{
    Task EnsureCollectionAsync(int dimensions, CancellationToken cancellationToken);

    Task UpsertAsync(
        IReadOnlyList<DocumentChunk> chunks,
        IReadOnlyList<ReadOnlyMemory<float>> embeddings,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SearchHit>> SearchAsync(
        ReadOnlyMemory<float> queryEmbedding,
        RetrievalQuery query,
        CancellationToken cancellationToken);

    /// <summary>Removes every chunk of a document version, used when a version is superseded or deleted.</summary>
    Task DeleteDocumentVersionAsync(
        string tenantId, Guid documentId, int version, CancellationToken cancellationToken);

    /// <summary>
    /// Updates the access rules stamped on a document's chunks.
    ///
    /// Needed because visibility is denormalised: changing it in the database alone would leave the
    /// vector store enforcing the old rule, which is the dangerous direction - a document narrowed
    /// to one role would keep answering everybody until it was next re-indexed.
    /// </summary>
    Task UpdateDocumentAccessAsync(
        string tenantId,
        Guid documentId,
        DocumentVisibility visibility,
        IReadOnlyList<string> allowedRoles,
        CancellationToken cancellationToken);
}

/// <summary>A citation the user can actually check.</summary>
public sealed record Citation(
    int Index,
    string DocumentName,
    int DocumentVersion,
    Guid DocumentId,
    string? SourceUri,
    string Excerpt);

/// <param name="Context">Formatted context block for the prompt, already bounded in size.</param>
/// <param name="Citations">Sources actually included in the context, in citation order.</param>
public sealed record GroundingContext(string Context, IReadOnlyList<Citation> Citations)
{
    public bool HasEvidence => Citations.Count > 0;

    public static GroundingContext Empty { get; } = new(string.Empty, []);
}
