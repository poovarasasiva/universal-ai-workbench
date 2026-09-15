namespace UniversalAIWorkbench.Application.Rag;

/// <summary>
/// Keyword search over indexed chunks.
///
/// The second candidate source, and the reason retrieval can now honestly call itself hybrid.
/// Before this, candidates came from vector similarity alone and were then re-scored lexically - so
/// a chunk that is an exact match for an error code or an order number, but does not make the dense
/// top-K, was never seen. Re-ranking cannot recover a candidate that was never a candidate.
///
/// The filters matter as much as the matching. Tenant, embedding version, current-version and the
/// document ACL are all applied **inside** the query, exactly as they are on the vector side.
/// Filtering afterwards would mean a caller spends their candidate budget on chunks they may not
/// read - quietly degrading their own results, and leaking the existence of a restricted document
/// through how many came back.
/// </summary>
public interface ILexicalSearch
{
    /// <summary>
    /// Chunks matching the query's words, best first.
    ///
    /// Returns an empty list rather than throwing when the query has nothing searchable in it -
    /// punctuation, or words the dictionary strips. An empty lexical side is a normal outcome and
    /// the dense side still answers.
    /// </summary>
    Task<IReadOnlyList<SearchHit>> SearchAsync(
        RetrievalQuery query, int limit, CancellationToken cancellationToken);
}

/// <summary>
/// Writes chunks into the keyword index.
///
/// Separate from the search side because they have different callers and different failure
/// consequences: a failed write leaves retrieval degraded but correct, while a failed search is one
/// half of an answer.
/// </summary>
public interface ILexicalIndexWriter
{
    /// <summary>
    /// Indexes a document version's chunks, replacing anything previously indexed for that version.
    ///
    /// Keyed by document and version number rather than by a version row id, because that is the
    /// identity ingestion already has in hand - and a key the caller has to fetch is a key that
    /// eventually gets fetched wrongly.
    /// </summary>
    Task IndexAsync(
        Guid documentId,
        int version,
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken);

    /// <summary>
    /// Marks every chunk of a document superseded.
    ///
    /// Mirrors what the vector side does on a new version. The two must agree: a chunk current in
    /// one index and superseded in the other would have the fusion rank a live result against a
    /// stale one.
    /// </summary>
    Task SupersedeAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>Removes a document's chunks entirely.</summary>
    Task RemoveAsync(Guid documentId, CancellationToken cancellationToken);
}
