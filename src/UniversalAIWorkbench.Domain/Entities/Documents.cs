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

    /// <summary>
    /// Who inside the tenant may retrieve this document.
    ///
    /// Tenant isolation answers "whose data is this". It does not answer "which of our own people
    /// should see it", and until now nothing did: any caller holding knowledge.read could retrieve
    /// every indexed document in their tenant. That is a defensible model for a shared handbook and
    /// the wrong one the moment somebody uploads a salary review.
    /// </summary>
    public DocumentVisibility Visibility { get; set; } = DocumentVisibility.Tenant;

    /// <summary>
    /// Roles that may read this when <see cref="Visibility"/> is Restricted. Comma-separated.
    ///
    /// Roles rather than user ids, to match how the rest of the platform decides things: a person
    /// who changes job changes role, and a document restricted to named individuals quietly becomes
    /// unreadable by the people who now do that job - or readable by someone who no longer does.
    ///
    /// An empty list with Restricted visibility means nobody can retrieve it. That is deliberate:
    /// the safe reading of "restricted to nothing" is nothing, not everything.
    ///
    /// Stored wrapped in delimiters - ",Admin,Analyst," - so a SQL containment test is exact. A
    /// plain comma-separated list would make "Admin" match "SuperAdmin", which is a privilege
    /// escalation hiding in a string comparison.
    /// </summary>
    public string? AllowedRoles { get; set; }

    public List<DocumentVersion> Versions { get; set; } = [];

    /// <summary>The roles as a set, empty when unrestricted or unset.</summary>
    public IReadOnlySet<string> AllowedRoleSet() => SplitRoles(AllowedRoles);

    /// <summary>Splits the stored form. Tolerates an unwrapped legacy value.</summary>
    public static IReadOnlySet<string> SplitRoles(string? stored) =>
        string.IsNullOrWhiteSpace(stored)
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : stored
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The canonical stored form: delimiter-wrapped, or null when there are none.
    ///
    /// One function builds it and one builds the matching predicate, so the two cannot drift into
    /// disagreeing about where the commas go - which would fail open.
    /// </summary>
    public static string? JoinRoles(IEnumerable<string>? roles)
    {
        var cleaned = (roles ?? [])
            .Where(role => !string.IsNullOrWhiteSpace(role))
            .Select(role => role.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return cleaned.Count == 0 ? null : $",{string.Join(',', cleaned)},";
    }

    /// <summary>The fragment a stored value must contain for this role to match, exactly.</summary>
    public static string RoleMatchToken(string role) => $",{role.Trim()},";
}

/// <summary>
/// How widely a document is readable inside its tenant.
///
/// Two values, deliberately. A richer scheme - per-user grants, groups, inheritance - is a real
/// feature with real design questions, and none of them were needed to fix the actual problem:
/// that there was no way to upload something not everyone should read.
/// </summary>
public enum DocumentVisibility
{
    /// <summary>Anyone in the tenant holding knowledge.read. The default, and the old behaviour.</summary>
    Tenant = 0,

    /// <summary>Only callers holding one of the document's allowed roles.</summary>
    Restricted = 1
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
