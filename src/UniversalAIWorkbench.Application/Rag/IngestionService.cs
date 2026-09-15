using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;

using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Application.Rag;

/// <param name="DocumentId">Existing document to add a version to; null creates a new document.</param>
/// <param name="Visibility">
/// Who inside the tenant may retrieve this. Defaults to the whole tenant, which is the behaviour
/// that existed before restriction was possible - so an existing caller that does not set it gets
/// exactly what it got before.
/// </param>
/// <param name="AllowedRoles">
/// Roles that may read it when restricted. Empty with Restricted visibility means nobody, which is
/// the safe reading of "restricted to nothing".
/// </param>
public sealed record IngestionRequest(
    string TenantId,
    string DocumentName,
    string ContentType,
    string Content,
    string UploadedBy,
    Guid? DocumentId = null,
    string? SourceUri = null,
    DocumentVisibility Visibility = DocumentVisibility.Tenant,
    IReadOnlyList<string>? AllowedRoles = null);

public sealed record IngestionResult(
    Guid DocumentId, int Version, int ChunkCount, string Hash, bool AlreadyIndexed);

/// <summary>
/// Store operations ingestion needs from the relational side. Kept as a port so the ingestion
/// pipeline itself stays free of EF Core.
/// </summary>
public interface IDocumentStore
{
    Task<(Guid DocumentId, int Version, bool IsDuplicate, int? SupersededVersion)> BeginVersionAsync(
        IngestionRequest request, string hash, long sizeBytes, CancellationToken cancellationToken);

    Task CompleteVersionAsync(
        Guid documentId, int version, int chunkCount, string embeddingVersion, CancellationToken cancellationToken);

    Task FailVersionAsync(Guid documentId, int version, string error, CancellationToken cancellationToken);

    /// <summary>
    /// Records where the original file was stored, once it is known.
    ///
    /// Separate from ingestion because the storage name is built from the document id and version,
    /// and neither exists until a version has been created. Naming the file before that meant
    /// guessing, and the guess was wrong: every upload was stored as "v1" regardless of which
    /// version it actually became.
    /// </summary>
    Task SetStorageUriAsync(
        Guid documentId, int version, string storageUri, CancellationToken cancellationToken);
}

/// <summary>
/// Parses, chunks, embeds and indexes content.
///
/// Ordering matters for correctness: the new version is indexed first, and only then is the old
/// version dropped from the vector store. Doing it the other way round would leave a window where
/// the knowledge base has no answer at all, which is worse than briefly having two.
/// </summary>
public sealed class IngestionService
{
    private readonly IVectorStore _vectorStore;
    private readonly ILexicalIndexWriter _lexicalIndex;
    private readonly IDocumentStore _documentStore;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddings;
    private readonly IOptionsMonitor<RagOptions> _ragOptions;
    private readonly IOptionsMonitor<AiOptions> _aiOptions;
    private readonly ILogger<IngestionService> _logger;

    public IngestionService(
        IVectorStore vectorStore,
        ILexicalIndexWriter lexicalIndex,
        IDocumentStore documentStore,
        IEmbeddingGenerator<string, Embedding<float>> embeddings,
        IOptionsMonitor<RagOptions> ragOptions,
        IOptionsMonitor<AiOptions> aiOptions,
        ILogger<IngestionService> logger)
    {
        _vectorStore = vectorStore;
        _lexicalIndex = lexicalIndex;
        _documentStore = documentStore;
        _embeddings = embeddings;
        _ragOptions = ragOptions;
        _aiOptions = aiOptions;
        _logger = logger;
    }

    public async Task<Result<IngestionResult>> IngestAsync(
        IngestionRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
        {
            return Error.Validation("ingest.empty_content", "The document contains no extractable text.");
        }

        var hash = ComputeHash(request.Content);
        var sizeBytes = System.Text.Encoding.UTF8.GetByteCount(request.Content);

        var (documentId, version, isDuplicate, supersededVersion) = await _documentStore
            .BeginVersionAsync(request, hash, sizeBytes, cancellationToken)
            .ConfigureAwait(false);

        if (isDuplicate)
        {
            // Identical bytes: re-embedding would burn compute to produce the same vectors and
            // would churn the version history for no semantic change.
            _logger.LogInformation(
                "Document {DocumentId} re-uploaded with identical content; keeping version {Version}.",
                documentId, version);

            return new IngestionResult(documentId, version, 0, hash, AlreadyIndexed: true);
        }

        var ragOptions = _ragOptions.CurrentValue;
        var embeddingVersion = _aiOptions.CurrentValue.Models.EmbeddingVersion;

        try
        {
            var texts = TextChunker.Split(request.Content, ragOptions.ChunkSize, ragOptions.ChunkOverlap);

            if (texts.Count == 0)
            {
                await _documentStore
                    .FailVersionAsync(documentId, version, "No chunks were produced.", cancellationToken)
                    .ConfigureAwait(false);

                return Error.Validation("ingest.no_chunks", "The document produced no indexable content.");
            }

            await _vectorStore
                .EnsureCollectionAsync(_aiOptions.CurrentValue.Models.EmbeddingDimensions, cancellationToken)
                .ConfigureAwait(false);

            var chunks = texts
                .Select((text, index) => new DocumentChunk
                {
                    // Deterministic per document/version/sequence, so re-indexing the same version
                    // overwrites its own points instead of duplicating them.
                    Id = DeterministicChunkId(documentId, version, index),
                    TenantId = request.TenantId,
                    DocumentId = documentId,
                    DocumentName = request.DocumentName,
                    DocumentVersion = version,
                    EmbeddingVersion = embeddingVersion,
                    Sequence = index,
                    Content = text,
                    IsCurrent = true,

                    // Stamped on every chunk, because the access check runs inside the vector
                    // query and a vector store cannot join back to the documents table.
                    Visibility = request.Visibility,
                    AllowedRoles = request.AllowedRoles ?? [],

                    SourceUri = request.SourceUri
                })
                .ToList();

            var vectors = await EmbedAsync(texts, cancellationToken).ConfigureAwait(false);

            await _vectorStore.UpsertAsync(chunks, vectors, cancellationToken).ConfigureAwait(false);

            // The same chunks into the keyword index. Both sides carry the same tenant, embedding
            // version, current-version flag and ACL, because retrieval fuses their two rankings and
            // a filter applied on one side only would let a chunk reach an answer through the other.
            //
            // Written after the vectors and before the old version is removed, so the two indexes
            // are never both empty for a document that used to be searchable.
            await _lexicalIndex
                .IndexAsync(documentId, version, chunks, cancellationToken)
                .ConfigureAwait(false);

            // Only now is the old version removed: the new one is already searchable.
            if (supersededVersion is { } superseded)
            {
                await _vectorStore
                    .DeleteDocumentVersionAsync(request.TenantId, documentId, superseded, cancellationToken)
                    .ConfigureAwait(false);
            }

            await _documentStore
                .CompleteVersionAsync(documentId, version, chunks.Count, embeddingVersion, cancellationToken)
                .ConfigureAwait(false);

            _logger.LogInformation(
                "Indexed {ChunkCount} chunks for document {DocumentId} version {Version}.",
                chunks.Count, documentId, version);

            return new IngestionResult(documentId, version, chunks.Count, hash, AlreadyIndexed: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The version row is marked failed rather than left Pending forever, so a stuck
            // document is visible as a failure instead of looking like work still in progress.
            _logger.LogError(ex, "Ingestion failed for document {DocumentId} version {Version}.", documentId, version);

            await _documentStore
                .FailVersionAsync(documentId, version, "Indexing failed.", CancellationToken.None)
                .ConfigureAwait(false);

            return Error.Dependency("ingest.failed", "The document could not be indexed.");
        }
    }

    /// <summary>
    /// Embeds in batches. Sending every chunk of a large document in one request is how a local
    /// embedding runtime gets pushed into a timeout or an out-of-memory condition.
    /// </summary>
    private async Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(
        IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        const int batchSize = 16;
        var vectors = new List<ReadOnlyMemory<float>>(texts.Count);

        for (var offset = 0; offset < texts.Count; offset += batchSize)
        {
            var batch = texts.Skip(offset).Take(batchSize).ToList();

            var generated = await _embeddings
                .GenerateAsync(batch, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            vectors.AddRange(generated.Select(embedding => embedding.Vector));
        }

        return vectors;
    }

    private static string ComputeHash(string content)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    private static string DeterministicChunkId(Guid documentId, int version, int sequence)
    {
        var seed = $"{documentId:N}:{version}:{sequence}";
        var hash = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(seed));
        return new Guid(hash).ToString();
    }
}
