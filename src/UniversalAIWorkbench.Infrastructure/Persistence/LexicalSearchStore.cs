using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Keyword search over chunks, in PostgreSQL.
///
/// Uses <c>to_tsvector('english', "Content")</c> in the predicate, matching the GIN expression index
/// created in the migration exactly. The expressions have to be identical or PostgreSQL will not use
/// the index, and the query silently becomes a sequential scan over every chunk in the tenant - fast
/// enough to pass a test and slow enough to matter in production, which is the worst combination.
/// </summary>
public sealed class LexicalSearchStore : ILexicalSearch, ILexicalIndexWriter
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly ILogger<LexicalSearchStore> _logger;

    public LexicalSearchStore(
        IDbContextFactory<WorkbenchDbContext> factory, ILogger<LexicalSearchStore> logger)
    {
        _factory = factory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(
        RetrievalQuery query, int limit, CancellationToken cancellationToken)
    {
        var terms = Searchable(query.Text);

        if (terms.Length == 0)
        {
            // Nothing a dictionary would index - punctuation, or only stop words. An empty lexical
            // side is a normal outcome; the dense side still answers.
            return [];
        }

        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Every filter the vector side applies, applied here, in SQL. The ACL clause is the one
        // that matters: a restricted chunk must be excluded from the candidate set rather than
        // from the results, or a caller pays for it out of their own budget and learns it exists.
        var candidates = db.DocumentChunkIndex
            .Where(chunk =>
                chunk.TenantId == query.TenantId
                && chunk.EmbeddingVersion == query.EmbeddingVersion
                && (!query.CurrentVersionsOnly || chunk.IsCurrent)
                && (chunk.Visibility == DocumentVisibility.Tenant
                    || chunk.AllowedRoles.Any(role => query.CallerRoles.Contains(role))));

        if (query.DocumentIds is { Count: > 0 })
        {
            var ids = query.DocumentIds.ToList();
            candidates = candidates.Where(chunk => ids.Contains(chunk.DocumentId));
        }

        var matched = await candidates
            .Where(chunk => EF.Functions
                .ToTsVector("english", chunk.Content)
                .Matches(EF.Functions.ToTsQuery("english", terms)))
            .Select(chunk => new
            {
                chunk,

                // Ranked by PostgreSQL rather than in memory. It knows term frequency across the
                // index; this process would be guessing from one row at a time.
                rank = EF.Functions
                    .ToTsVector("english", chunk.Content)
                    .Rank(EF.Functions.ToTsQuery("english", terms))
            })
            .OrderByDescending(result => result.rank)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return matched
            .Select(result => new SearchHit(
                new DocumentChunk
                {
                    Id = result.chunk.ChunkKey,
                    TenantId = result.chunk.TenantId,
                    DocumentId = result.chunk.DocumentId,
                    DocumentName = result.chunk.DocumentName,
                    DocumentVersion = result.chunk.DocumentVersionNumber,
                    EmbeddingVersion = result.chunk.EmbeddingVersion,
                    Sequence = result.chunk.Sequence,
                    Content = result.chunk.Content,
                    IsCurrent = result.chunk.IsCurrent,
                    Visibility = result.chunk.Visibility,
                    AllowedRoles = result.chunk.AllowedRoles,
                    SourceUri = result.chunk.SourceUri
                },

                // Postgres rank, not a probability. It is only ever used for ordering before
                // reciprocal-rank fusion, which cares about position rather than magnitude - and
                // presenting it as a normalised score would invite comparing it to a cosine
                // similarity, which it is not comparable to.
                result.rank))
            .ToList();
    }

    public async Task IndexAsync(
        Guid documentId,
        int version,
        IReadOnlyList<DocumentChunk> chunks,
        CancellationToken cancellationToken)
    {
        if (chunks.Count == 0)
        {
            return;
        }

        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Replaced rather than appended. Re-indexing a version that partly succeeded before would
        // otherwise leave both attempts in the index, and the same passage would compete with
        // itself for a place in the results.
        await db.DocumentChunkIndex
            .IgnoreQueryFilters()
            .Where(chunk => chunk.DocumentId == documentId
                && chunk.DocumentVersionNumber == version)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        db.DocumentChunkIndex.AddRange(chunks.Select(chunk => new DocumentChunkIndex
        {
            ChunkKey = chunk.Id,
            TenantId = chunk.TenantId,
            DocumentId = chunk.DocumentId,
            DocumentName = chunk.DocumentName,
            DocumentVersionNumber = chunk.DocumentVersion,
            Sequence = chunk.Sequence,
            Content = chunk.Content,
            EmbeddingVersion = chunk.EmbeddingVersion,
            IsCurrent = chunk.IsCurrent,
            Visibility = chunk.Visibility,
            AllowedRoles = chunk.AllowedRoles.ToList(),
            SourceUri = chunk.SourceUri
        }));

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogDebug(
            "Indexed {Count} chunk(s) for keyword search from document {Document} version {Version}.",
            chunks.Count, documentId, version);
    }

    public async Task SupersedeAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        await db.DocumentChunkIndex
            .IgnoreQueryFilters()
            .Where(chunk => chunk.DocumentId == documentId && chunk.IsCurrent)
            .ExecuteUpdateAsync(
                update => update.SetProperty(chunk => chunk.IsCurrent, false), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task RemoveAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        await db.DocumentChunkIndex
            .IgnoreQueryFilters()
            .Where(chunk => chunk.DocumentId == documentId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Turns a question into a tsquery whose terms are OR-ed.
    ///
    /// **Why not `plainto_tsquery`.** It was used first, and it looked right: it handles stop words
    /// and stemming itself and takes plain text. It also ANDs every term. A question like "What does
    /// error code ZX88291 mean?" becomes `'error' & 'code' & 'zx88291' & 'mean'`, which a runbook
    /// containing the first three but not "mean" does not satisfy - so the lexical side returned
    /// nothing at all, for every natural-language question, while looking entirely implemented.
    ///
    /// That is the wrong semantics for retrieval. A candidate set wants documents that match *some*
    /// of the question, ranked by how well; `ts_rank` already does the ranking. AND is right for a
    /// filter and wrong for a search.
    ///
    /// Terms are reduced to letters and digits before being joined, so nothing a caller types can
    /// reach tsquery's own syntax - `&`, `|`, `!`, `:` and parentheses all mean something there, and
    /// an unbalanced one is an exception rather than a bad search.
    /// </summary>
    public static string Searchable(string text)
    {
        var terms = text
            .Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => new string(word.Where(char.IsLetterOrDigit).ToArray()))

            // Single characters match a great deal and mean almost nothing, and an empty term is a
            // syntax error rather than a wasted one.
            .Where(word => word.Length > 1)
            .Select(word => word.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)

            // Bounded. A pathological question should not produce a tsquery with a thousand
            // branches, and beyond a couple of dozen terms the ranking stops being about the
            // question at all.
            .Take(24)
            .ToList();

        return string.Join(" | ", terms);
    }
}
