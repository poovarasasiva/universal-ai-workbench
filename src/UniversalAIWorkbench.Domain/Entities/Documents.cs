namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// A logical document. Its content lives in versions, never on the document itself, so that
/// replacing a file is always an additive operation.
/// </summary>
public sealed class Document : TenantEntity
{
    public required string Name { get; set; }

    public required string ContentType { get; set; }

    public required string UploadedBy { get; set; }

    public DocumentStatus Status { get; set; } = DocumentStatus.Active;

    /// <summary>Version number currently treated as current. Retrieval filters on this by default.</summary>
    public int CurrentVersion { get; set; }

    public List<DocumentVersion> Versions { get; set; } = [];
}

public enum DocumentStatus
{
    Active = 0,
    Archived = 1,
    Deleted = 2
}

/// <summary>
/// One immutable revision of a document.
///
/// A document is never silently overwritten: uploading replacement content creates a new version,
/// marks the previous one superseded, and re-indexes. Without this, a RAG answer could cite a
/// policy that has since changed while appearing perfectly well-grounded - the worst kind of
/// wrong answer, because it carries a citation.
/// </summary>
public sealed class DocumentVersion
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid DocumentId { get; set; }

    public Document? Document { get; set; }

    public required string TenantId { get; set; }

    public int Version { get; set; }

    /// <summary>SHA-256 of the content. Used to detect a re-upload of identical bytes.</summary>
    public required string Hash { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>Storage location. A local volume path locally, a blob URI in the cloud profile.</summary>
    public required string StorageUri { get; set; }

    public ProcessingStatus ProcessingStatus { get; set; } = ProcessingStatus.Pending;

    public string? ProcessingError { get; set; }

    /// <summary>
    /// Stamped from the embedding configuration at index time. Retrieval must never mix vectors
    /// produced by different embedding models, because their distances are not comparable.
    /// </summary>
    public string? EmbeddingVersion { get; set; }

    public int ChunkCount { get; set; }

    /// <summary>False once a newer version exists. Superseded versions are retained, not deleted.</summary>
    public bool IsCurrent { get; set; } = true;

    public required string UploadedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? IndexedAt { get; set; }
}

public enum ProcessingStatus
{
    Pending = 0,
    Extracting = 1,
    Chunking = 2,
    Embedding = 3,
    Completed = 4,
    Failed = 5
}
