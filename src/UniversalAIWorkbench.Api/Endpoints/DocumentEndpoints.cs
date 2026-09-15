using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Documents;
using UniversalAIWorkbench.Application.Storage;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Documents;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// Document upload, listing and version history.
///
/// The order of operations here is the security design. A file is validated - extension, size,
/// signature - before anything reads it as a document, and parsed before anything is stored or
/// indexed. A file that fails validation never reaches a parser, and a file that fails parsing
/// never reaches the vector store.
///
/// The extracted text is untrusted input from that point on. It is not treated as special: it
/// goes through the same ingestion path as pasted content, which fences retrieved passages as
/// data before they enter a prompt.
/// </summary>
public static class DocumentEndpoints
{
    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/documents")
            .WithTags("Documents");

        // Upload is metered as AI work, because it is: parsing, chunking and embedding a document
        // occupies the same model that answers questions, and letting uploads run unbounded would
        // starve chat.
        group.MapPost("/", UploadAsync)
            .WithName("UploadDocument")
            .WithSummary("Uploads a file, extracts its text and indexes it as a new version.")
            .DisableAntiforgery()
            .RequireRateLimiting(RateLimiting.Ai);

        // Reads are metered as ordinary API calls, because that is all they are.
        //
        // These three were previously in the AI group with upload, and the AI policy is a
        // CONCURRENCY limiter of two with a queue of four - sized for model calls that take tens
        // of seconds. So listing documents, which is one indexed SELECT, had to queue behind
        // whatever the model was doing: ask a question, browse to Knowledge while it thinks, and
        // the list returns 429. The symptom looked like the UI hammering the API. It was a plain
        // database read wearing a model call's rate limit.
        group.MapGet("/", ListAsync)
            .WithName("ListDocuments")
            .WithSummary("Lists documents for the caller's tenant.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapPut("/{id:guid}/access", SetAccessAsync)
            .WithName("SetDocumentAccess")
            .WithSummary("Changes who inside the tenant may read a document.")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapGet("/{id:guid}/versions", VersionsAsync)
            .WithName("ListDocumentVersions")
            .WithSummary("Returns the version history of a document.")
            .RequireRateLimiting(RateLimiting.Api);

        // Static metadata. It reads no database at all.
        group.MapGet("/formats", Formats)
            .WithName("ListDocumentFormats")
            .WithSummary("Lists supported upload formats and limits.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    private static IResult Formats(DocumentParserRegistry registry) =>
        TypedResults.Ok(new
        {
            extensions = registry.SupportedExtensions.Order().Select(item => $".{item}"),
            maxUploadBytes = DocumentLimits.MaxUploadBytes,
            maxExtractedCharacters = DocumentLimits.MaxExtractedCharacters,
            note =
                "A scanned PDF contains images rather than text and cannot be indexed locally. "
                + "Optical recognition is part of the cloud profile."
        });

    /// <param name="restrictedTo">
    /// Comma-separated roles that may read this document. Omit it and the document is readable by
    /// the whole tenant, which is what every upload did before restriction existed - so an
    /// existing client keeps working unchanged.
    /// </param>
    private static async Task<IResult> UploadAsync(
        IFormFile file,
        HttpContext context,
        DocumentParserRegistry registry,
        IDocumentStorage storage,
        IngestionService ingestion,
        IDocumentStore documents,
        TenantProvider tenantProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken,
        [FromForm] string? restrictedTo = null)
    {
        var logger = loggerFactory.CreateLogger("DocumentUpload");
        var caller = CallerContextResolver.Resolve(context);
        tenantProvider.Assign(caller.TenantId);

        var roles = Document.SplitRoles(restrictedTo).ToList();

        // Restricted when roles were named, tenant-visible otherwise. Inferred from the argument
        // rather than taken as a separate flag, so there is no way to send "restricted" with no
        // roles by accident and no way to send roles that quietly do nothing.
        var visibility = roles.Count > 0
            ? DocumentVisibility.Restricted
            : DocumentVisibility.Tenant;

        // An uploader cannot restrict a document to a role they do not hold themselves. Otherwise
        // any uploader could write a document into a role they have no part in - or lock one away
        // from everybody including themselves, which is a support ticket rather than a feature.
        var unheld = roles.Where(role => !caller.Roles.Contains(role)).ToList();

        if (unheld.Count > 0)
        {
            return Error.Forbidden(
                    "document.role_not_held",
                    $"You cannot restrict a document to a role you do not hold: {string.Join(", ", unheld)}.")
                .ToProblem(context);
        }

        if (!caller.Has(Permissions.DocumentWrite))
        {
            return Error.Forbidden("document.write_denied", "You may not upload documents.")
                .ToProblem(context);
        }

        if (file.Length == 0)
        {
            return Error.Validation("document.empty_upload", "The file is empty.").ToProblem(context);
        }

        if (file.Length > DocumentLimits.MaxUploadBytes)
        {
            return Error.Validation(
                    "document.too_large",
                    $"The file is {file.Length / 1024 / 1024}MB. The limit is "
                    + $"{DocumentLimits.MaxUploadBytes / 1024 / 1024}MB.")
                .ToProblem(context);
        }

        // The original name is used only to pick a parser and to label the document. It never
        // becomes a path - SafeFileName builds the storage name from an id and a version.
        var originalName = Path.GetFileName(file.FileName);

        var parser = registry.Resolve(originalName);
        if (!parser.IsSuccess)
        {
            return parser.Error!.ToProblem(context);
        }

        await using var upload = file.OpenReadStream();

        // Signature check before parsing. The declared content type and the extension are both
        // supplied by the caller, so neither is evidence; the leading bytes are.
        var header = new byte[8];
        var headerLength = await upload.ReadAtLeastAsync(
            header, header.Length, throwOnEndOfStream: false, cancellationToken);

        var signature = FileSignature.Verify(
            Path.GetExtension(originalName), header.AsSpan(0, headerLength));

        if (!signature.IsSuccess)
        {
            logger.LogWarning(
                "Rejected {FileName} from {UserId}: signature does not match its extension.",
                originalName, caller.UserId);

            return signature.Error!.ToProblem(context);
        }

        // Rewound because the signature check consumed the first bytes. Buffered rather than
        // re-opened so the parser and the store see exactly the bytes that were validated, not a
        // second read that could differ.
        using var buffered = new MemoryStream();
        buffered.Write(header, 0, headerLength);
        await upload.CopyToAsync(buffered, cancellationToken);
        buffered.Position = 0;

        var parsed = await parser.Value.ParseAsync(buffered, cancellationToken);
        if (!parsed.IsSuccess)
        {
            return parsed.Error!.ToProblem(context);
        }

        var documentName = Path.GetFileNameWithoutExtension(originalName);

        // Indexed before the file is stored, deliberately, and this ordering was wrong at first.
        //
        // The storage name is built from the document id and version, and neither exists until a
        // version has been created - so storing first meant guessing, and the guess was always
        // "v1". A second upload of the same document was indexed as version 2 and filed as v1.
        //
        // Ingesting first also means a file is never stored for content that could not be
        // indexed, so a failed ingest leaves nothing orphaned on disk.
        var result = await ingestion.IngestAsync(
            new IngestionRequest(
                caller.TenantId,
                documentName,
                file.ContentType,
                parsed.Value.Text,
                caller.UserId,
                DocumentId: null,
                SourceUri: null,
                Visibility: visibility,
                AllowedRoles: roles),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return result.Error!.ToProblem(context);
        }

        // A duplicate produced no new version, so there is nothing new to file. Re-storing would
        // overwrite the existing file with identical bytes for no reason.
        if (!result.Value.AlreadyIndexed)
        {
            buffered.Position = 0;

            var storageUri = await storage.StoreAsync(
                caller.TenantId,
                SafeFileName.Create(result.Value.DocumentId, result.Value.Version, originalName),
                buffered,
                cancellationToken);

            await documents.SetStorageUriAsync(
                result.Value.DocumentId, result.Value.Version, storageUri, cancellationToken);
        }

        logger.LogInformation(
            "Indexed {FileName} as {DocumentName} version {Version} ({Chunks} chunks).",
            originalName, documentName, result.Value.Version, result.Value.ChunkCount);

        return TypedResults.Ok(new
        {
            result.Value.DocumentId,
            result.Value.Version,
            result.Value.ChunkCount,
            result.Value.AlreadyIndexed,
            name = documentName,
            extracted = parsed.Value.Detail,
            // Surfaced rather than buried. A caller told the file was indexed will trust an answer
            // drawn from part of it.
            truncated = parsed.Value.Truncated,
            warning = parsed.Value.Truncated
                ? "Only part of this file was indexed. Answers may omit content beyond the limit."
                : null,
            correlationId = caller.CorrelationId
        });
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.DocumentRead))
        {
            return Error.Forbidden("document.read_denied", "You may not list documents.")
                .ToProblem(context);
        }

        // The same rule the vector store enforces, applied to the metadata. Without it a caller
        // could not retrieve a restricted document's content but could still see its name, its
        // size and when it changed - which is often the part that matters.
        //
        // Matched on the delimiter-wrapped token so "Admin" cannot match "SuperAdmin".
        var roleTokens = caller.Roles.Select(Document.RoleMatchToken).ToList();

        var documents = await db.Documents
            .AsNoTracking()
            .Where(document => document.Visibility == DocumentVisibility.Tenant
                || (document.AllowedRoles != null
                    && roleTokens.Any(token => document.AllowedRoles.Contains(token))))
            .OrderByDescending(document => document.UpdatedAt)
            .Take(100)
            .Select(document => new
            {
                document.Id,
                document.Name,
                document.ContentType,
                document.CurrentVersion,
                status = document.Status.ToString(),
                document.UploadedBy,
                document.UpdatedAt,
                versions = document.Versions.Count
            })
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new { documents, correlationId = caller.CorrelationId });
    }

    /// <summary>
    /// Version history.
    ///
    /// Superseded versions are listed rather than hidden. They are retained deliberately - a
    /// reader checking a citation needs to see that version 2 replaced version 1, and when.
    /// </summary>
    /// <summary>
    /// Changes who may read a document.
    ///
    /// Writes to both the database and the vector store, and the order matters. The vector store
    /// is updated first when a document is being NARROWED, so there is no window in which the
    /// database says restricted while retrieval still answers everybody. When widening, the
    /// database goes first for the same reason in reverse - the window that exists is one where
    /// the document is less visible than intended, which is the safe direction to be wrong in.
    /// </summary>
    private static async Task<IResult> SetAccessAsync(
        Guid id,
        [FromBody] DocumentAccessRequest request,
        HttpContext context,
        WorkbenchDbContext db,
        IVectorStore vectorStore,
        TenantProvider tenantProvider,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.DocumentWrite))
        {
            return Error.Forbidden("document.write_denied", "You may not change document access.")
                .ToProblem(context);
        }

        var document = await db.Documents
            .FirstOrDefaultAsync(record => record.Id == id, cancellationToken);

        // Reported as absent rather than forbidden when the caller cannot already read it, so this
        // route cannot be used to discover which restricted documents exist.
        if (document is null
            || (document.Visibility == DocumentVisibility.Restricted
                && !document.AllowedRoleSet().Overlaps(caller.Roles)))
        {
            return Error.NotFound("document.not_found", "No such document.").ToProblem(context);
        }

        var roles = Document.SplitRoles(request.RestrictedTo).ToList();

        var unheld = roles.Where(role => !caller.Roles.Contains(role)).ToList();

        if (unheld.Count > 0)
        {
            return Error.Forbidden(
                    "document.role_not_held",
                    $"You cannot restrict a document to a role you do not hold: {string.Join(", ", unheld)}.")
                .ToProblem(context);
        }

        var visibility = roles.Count > 0
            ? DocumentVisibility.Restricted
            : DocumentVisibility.Tenant;

        var narrowing = visibility == DocumentVisibility.Restricted
            && document.Visibility == DocumentVisibility.Tenant;

        if (narrowing)
        {
            await vectorStore
                .UpdateDocumentAccessAsync(caller.TenantId, id, visibility, roles, cancellationToken)
                .ConfigureAwait(false);
        }

        document.Visibility = visibility;
        document.AllowedRoles = Document.JoinRoles(roles);

        await db.SaveChangesAsync(cancellationToken);

        if (!narrowing)
        {
            await vectorStore
                .UpdateDocumentAccessAsync(caller.TenantId, id, visibility, roles, cancellationToken)
                .ConfigureAwait(false);
        }

        return TypedResults.Ok(new
        {
            id,
            visibility = visibility.ToString(),
            restrictedTo = roles
        });
    }

    private static async Task<IResult> VersionsAsync(
        Guid id,
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.DocumentRead))
        {
            return Error.Forbidden("document.read_denied", "You may not read documents.")
                .ToProblem(context);
        }

        var document = await db.Documents
            .AsNoTracking()
            .Include(record => record.Versions)
            .FirstOrDefaultAsync(record => record.Id == id, cancellationToken);

        // A restricted document the caller may not read is reported as absent, not as forbidden.
        // Saying "you may not see this document" confirms it exists, its id is real, and somebody
        // thought it worth restricting - which is most of what an attacker wanted to know.
        if (document is not null
            && document.Visibility == DocumentVisibility.Restricted
            && !document.AllowedRoleSet().Overlaps(caller.Roles))
        {
            document = null;
        }

        if (document is null)
        {
            return Error.NotFound("document.not_found", "No such document.").ToProblem(context);
        }

        return TypedResults.Ok(new
        {
            document.Id,
            document.Name,
            document.CurrentVersion,
            versions = document.Versions
                .OrderByDescending(version => version.Version)
                .Select(version => new
                {
                    version.Version,
                    version.IsCurrent,
                    version.SizeBytes,
                    version.ChunkCount,
                    version.EmbeddingVersion,
                    processingStatus = version.ProcessingStatus.ToString(),
                    version.ProcessingError,
                    version.UploadedBy,
                    version.CreatedAt,
                    version.IndexedAt,
                    // Truncated: enough to confirm two uploads were identical, too little to be
                    // useful for anything else.
                    hash = version.Hash[..Math.Min(12, version.Hash.Length)]
                }),
            correlationId = caller.CorrelationId
        });
    }
}

/// <param name="RestrictedTo">
/// Comma-separated roles that may read the document. Empty or absent makes it readable by the
/// whole tenant again.
/// </param>
public sealed record DocumentAccessRequest(string? RestrictedTo);
