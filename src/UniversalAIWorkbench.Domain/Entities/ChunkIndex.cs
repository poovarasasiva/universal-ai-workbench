namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// A chunk's text, indexed for keyword search.
///
/// The second copy of something already in the vector store, which needs justifying.
///
/// Retrieval called itself hybrid and was not. It fetched candidates by vector similarity and then
/// re-scored *those same candidates* lexically - so a chunk that is an exact match for an error code
/// or an order number, but does not make the dense top-30, was never seen at all. That is precisely
/// the case dense retrieval is weakest on and lexical retrieval is for, and re-ranking cannot
/// recover a candidate that was never a candidate.
///
/// Fixing it means a second candidate source, and a keyword index has to live where keyword search
/// works. The vector store cannot do it, so the text lives in both places.
///
/// The duplication has a real cost and it is worth naming: ingestion writes twice, and a re-index
/// has to keep the two in step or retrieval starts fusing a current dense result with a stale
/// lexical one. `IsCurrent` and `EmbeddingVersion` are carried here for exactly that reason - the
/// filters are the same on both sides, so a mismatch shows up as nothing returned rather than as
/// something wrong returned.
/// </summary>
public sealed class DocumentChunkIndex : TenantEntity
{
    /// <summary>
    /// The chunk's id in the vector store.
    ///
    /// Carried so the two candidate sets can be recognised as describing the same chunk. Fusion
    /// combines rankings by identity; if the lexical side invented its own ids, a chunk found by
    /// both paths would be counted twice and rank above one found by neither.
    /// </summary>
    public required string ChunkKey { get; set; }

    public Guid DocumentId { get; set; }

    public required string DocumentName { get; set; }

    public int DocumentVersionNumber { get; set; }

    /// <summary>Position in the document. Carried so results can be shown in reading order.</summary>
    public int Sequence { get; set; }

    public required string Content { get; set; }

    /// <summary>
    /// The embedding version this chunk was indexed under.
    ///
    /// Not because lexical search needs an embedding, but because the two candidate sets must be
    /// drawn from the same generation of the index. Fusing a chunk from the current embedding
    /// version with one from a superseded re-index would rank two different documents' text against
    /// each other as though they were alternatives.
    /// </summary>
    public required string EmbeddingVersion { get; set; }

    /// <summary>False once a newer version supersedes it. Excluded from retrieval by default.</summary>
    public bool IsCurrent { get; set; } = true;

    /// <summary>
    /// Denormalised from the document, exactly as it is on the vector side.
    ///
    /// The access rule has to run inside the query on both paths. Filtering after retrieval would
    /// mean a caller spends their candidate budget on chunks they may not read - quietly degrading
    /// their own results, and leaking the existence of a document through how many came back.
    /// </summary>
    public DocumentVisibility Visibility { get; set; } = DocumentVisibility.Tenant;

    /// <summary>Roles permitted to retrieve this chunk when restricted.</summary>
    public List<string> AllowedRoles { get; set; } = [];

    public string? SourceUri { get; set; }

    // There is deliberately no tsvector property here.
    //
    // Modelling one would mean referencing Npgsql from Domain, and Domain references nothing - a
    // rule LayeringTests asserts, because the innermost layer knowing about a particular database
    // is how every other layering argument gets lost.
    //
    // The index is a GIN expression index over to_tsvector('english', "Content"), created in the
    // migration. The query uses the identical expression, so PostgreSQL uses the index and the
    // searchable form cannot drift from the content: it is computed from it, every time, by the
    // database.
}
