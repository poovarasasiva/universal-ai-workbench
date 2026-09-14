using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Relational side of document versioning.
///
/// A new version is created rather than an existing one mutated, and the previous version is
/// flagged superseded in the same transaction as the new one is created. Without that atomicity
/// the system could briefly present two current versions, and retrieval would then cite whichever
/// one it happened to find.
/// </summary>
public sealed class DocumentStore : IDocumentStore
{
    private readonly WorkbenchDbContext _db;

    public DocumentStore(WorkbenchDbContext db) => _db = db;

    /// <summary>
    /// Runs the whole read-decide-write sequence inside the connection retry strategy.
    ///
    /// EF Core refuses a user-initiated transaction under a retrying strategy, and it is right to:
    /// on a transient failure the strategy would otherwise replay only part of the sequence. The
    /// version decision depends on what the read saw, so the read and the write have to be retried
    /// together as one unit or not at all.
    /// </summary>
    public Task<(Guid DocumentId, int Version, bool IsDuplicate, int? SupersededVersion)> BeginVersionAsync(
        IngestionRequest request, string hash, long sizeBytes, CancellationToken cancellationToken)
    {
        var strategy = _db.Database.CreateExecutionStrategy();

        return strategy.ExecuteAsync(
            state: (request, hash, sizeBytes),
            operation: (_, state, token) =>
                BeginVersionCoreAsync(state.request, state.hash, state.sizeBytes, token),
            verifySucceeded: null,
            cancellationToken);
    }

    private async Task<(Guid DocumentId, int Version, bool IsDuplicate, int? SupersededVersion)> BeginVersionCoreAsync(
        IngestionRequest request, string hash, long sizeBytes, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var document = request.DocumentId is { } id
            ? await _db.Documents
                .Include(entity => entity.Versions)
                .FirstOrDefaultAsync(entity => entity.Id == id, cancellationToken).ConfigureAwait(false)
            : await _db.Documents
                .Include(entity => entity.Versions)
                .FirstOrDefaultAsync(
                    entity => entity.Name == request.DocumentName && entity.TenantId == request.TenantId,
                    cancellationToken).ConfigureAwait(false);

        if (document is null)
        {
            document = new Document
            {
                TenantId = request.TenantId,
                Name = request.DocumentName,
                ContentType = request.ContentType,
                UploadedBy = request.UploadedBy,
                CurrentVersion = 0,
                Visibility = request.Visibility,
                AllowedRoles = Document.JoinRoles(request.AllowedRoles)
            };

            _db.Documents.Add(document);
        }

        var current = document.Versions
            .Where(version => version.IsCurrent)
            .OrderByDescending(version => version.Version)
            .FirstOrDefault();

        // Identical content: nothing semantic has changed, so the existing version stands.
        if (current is not null && string.Equals(current.Hash, hash, StringComparison.Ordinal))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (document.Id, current.Version, true, null);
        }

        var nextVersion = document.Versions.Count == 0
            ? 1
            : document.Versions.Max(version => version.Version) + 1;

        if (current is not null)
        {
            current.IsCurrent = false;
        }

        _db.DocumentVersions.Add(new DocumentVersion
        {
            DocumentId = document.Id,
            TenantId = request.TenantId,
            Version = nextVersion,
            Hash = hash,
            SizeBytes = sizeBytes,
            StorageUri = request.SourceUri ?? $"inline://{document.Id:N}/{nextVersion}",
            ProcessingStatus = ProcessingStatus.Embedding,
            UploadedBy = request.UploadedBy,
            IsCurrent = true
        });

        document.CurrentVersion = nextVersion;
        document.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        return (document.Id, nextVersion, false, current?.Version);
    }

    public async Task CompleteVersionAsync(
        Guid documentId, int version, int chunkCount, string embeddingVersion, CancellationToken cancellationToken)
    {
        var entity = await _db.DocumentVersions
            .FirstOrDefaultAsync(
                record => record.DocumentId == documentId && record.Version == version, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return;
        }

        entity.ProcessingStatus = ProcessingStatus.Completed;
        entity.ChunkCount = chunkCount;
        entity.EmbeddingVersion = embeddingVersion;
        entity.IndexedAt = DateTimeOffset.UtcNow;
        entity.ProcessingError = null;

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetStorageUriAsync(
        Guid documentId, int version, string storageUri, CancellationToken cancellationToken)
    {
        var entity = await _db.DocumentVersions
            .FirstOrDefaultAsync(
                record => record.DocumentId == documentId && record.Version == version, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return;
        }

        entity.StorageUri = storageUri;
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task FailVersionAsync(
        Guid documentId, int version, string error, CancellationToken cancellationToken)
    {
        var entity = await _db.DocumentVersions
            .FirstOrDefaultAsync(
                record => record.DocumentId == documentId && record.Version == version, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            return;
        }

        entity.ProcessingStatus = ProcessingStatus.Failed;
        // A safe summary only: the underlying exception is logged, not persisted where it could
        // surface in an API response.
        entity.ProcessingError = error;

        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
