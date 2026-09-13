using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Documents;

namespace UniversalAIWorkbench.Infrastructure.Documents;

/// <summary>
/// Where an uploaded file is kept.
///
/// A port rather than direct file access, so the cloud profile can substitute Blob Storage
/// without the upload path knowing. The surface is deliberately two methods - the platform stores
/// a file and later reads it back, and nothing else.
/// </summary>
public interface IDocumentStorage
{
    /// <returns>A URI recorded on the document version, used to read the file back.</returns>
    Task<string> StoreAsync(
        string tenantId, string fileName, Stream content, CancellationToken cancellationToken);

    /// <summary>
    /// Opens a stored file for a caller acting as <paramref name="tenantId"/>.
    ///
    /// The tenant is a parameter rather than something the adapter reads out of the URI, because a
    /// stored URI is data that has been to a database and back. Without it an adapter can only
    /// check that a path stays inside its own root or container - which it does, while saying
    /// nothing about whose files are inside it.
    ///
    /// That gap was found by writing the Blob adapter: a stored URI containing "../" is normalised
    /// by System.Uri before any check runs, so the name that comes out is a perfectly valid one
    /// belonging to a different tenant. The traversal defeats itself and lands somewhere real.
    /// </summary>
    Task<Stream?> OpenAsync(string tenantId, string storageUri, CancellationToken cancellationToken);
}

/// <summary>
/// Local disk, for the free profile.
///
/// Files are written under a per-tenant directory, which is a containment measure rather than an
/// access control: authorization happens before anything reaches here, and this ensures that a
/// bug in path handling cannot reach another tenant's files even so.
///
/// Every path is resolved and then checked to be inside the root before use. That check is the
/// one that matters, because a filename arrives from outside the system and traversal is what it
/// would be used for.
/// </summary>
public sealed class LocalFileStorage : IDocumentStorage
{
    private readonly string _root;
    private readonly ILogger<LocalFileStorage> _logger;

    public LocalFileStorage(IConfiguration configuration, ILogger<LocalFileStorage> logger)
    {
        _logger = logger;

        var configured = configuration["Documents:StoragePath"]
            ?? Path.Combine(AppContext.BaseDirectory, "document-store");

        _root = Path.GetFullPath(configured);
        Directory.CreateDirectory(_root);
    }

    public async Task<string> StoreAsync(
        string tenantId, string fileName, Stream content, CancellationToken cancellationToken)
    {
        var tenantDirectory = ResolveWithinRoot(SafeSegment(tenantId));
        Directory.CreateDirectory(tenantDirectory);

        var path = ResolveWithinRoot(Path.Combine(SafeSegment(tenantId), SafeSegment(fileName)));

        // FileMode.Create rather than CreateNew: storage names include the document id and
        // version, so a collision means the same version is being re-indexed, and overwriting is
        // the correct outcome.
        await using var file = new FileStream(
            path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 81_920, useAsync: true);

        await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Stored {Bytes} bytes for tenant {TenantId}.", file.Length, tenantId);

        return $"file://{Path.GetRelativePath(_root, path).Replace('\\', '/')}";
    }

    public Task<Stream?> OpenAsync(
        string tenantId, string storageUri, CancellationToken cancellationToken)
    {
        if (!storageUri.StartsWith("file://", StringComparison.Ordinal))
        {
            // An inline:// URI is what pasted content records. There is no file to open.
            return Task.FromResult<Stream?>(null);
        }

        var relative = storageUri["file://".Length..];

        // Checked before the path is resolved, because resolution is what erases the evidence:
        // "acme/../contoso/x.pdf" resolves to a real file belonging to contoso, and a root check
        // passes it happily.
        if (!BelongsToTenant(relative, tenantId))
        {
            _logger.LogError(
                "Stored URI {Uri} does not belong to tenant {TenantId}; refusing to open it.",
                storageUri, tenantId);

            return Task.FromResult<Stream?>(null);
        }

        string path;

        try
        {
            path = ResolveWithinRoot(relative);
        }
        catch (InvalidOperationException)
        {
            // A stored URI that escapes the root should never exist. If one does, it is either a
            // bug or tampering, and either way refusing is right.
            _logger.LogError("Stored URI {Uri} resolves outside the document root.", storageUri);
            return Task.FromResult<Stream?>(null);
        }

        if (!File.Exists(path))
        {
            return Task.FromResult<Stream?>(null);
        }

        // Ownership of this stream transfers to the caller, which is why it is not disposed here
        // and must not be. Static analysis reports it as an undisposed local, and that is the
        // limit of what the tool can see: the method's contract is to hand back an open stream,
        // and disposing it would return something already closed.
        Stream stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81_920, useAsync: true);

        return Task.FromResult<Stream?>(stream);
    }

    /// <summary>
    /// Resolves a path and refuses anything that lands outside the root.
    ///
    /// Done after full resolution rather than by inspecting the input for "..", because there are
    /// many ways to express a traversal and only one way to be certain it did not happen: ask the
    /// filesystem where the path actually points.
    /// </summary>
    private string ResolveWithinRoot(string relative)
    {
        // Rejected before combining, not after.
        //
        // Path.Combine silently discards everything before a rooted argument, so combining a
        // store root with "/etc/passwd" yields "/etc/passwd" and the root is gone. The
        // containment check below does catch that - but only because it runs afterwards, which
        // makes this method's safety depend on the order of two statements rather than on a
        // stated precondition. A rooted path is never legitimate here, so it is refused where it
        // arrives.
        if (Path.IsPathRooted(relative))
        {
            throw new InvalidOperationException(
                "A rooted path cannot be resolved inside the document store.");
        }

        var combined = Path.GetFullPath(Path.Combine(_root, relative));

        // The separator on the root prevents a sibling directory whose name merely starts with
        // the root's name from passing - "/data/store-evil" against a root of "/data/store".
        var rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(rootWithSeparator, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The resolved path is outside the document store.");
        }

        return combined;
    }

    /// <summary>
    /// Whether a stored relative path sits under this tenant's directory.
    ///
    /// Compared against the sanitised tenant name, because that is what StoreAsync wrote - a
    /// comparison against the raw claim would reject every file belonging to a tenant whose id
    /// contains a character the sanitiser drops.
    /// </summary>
    private static bool BelongsToTenant(string relativePath, string tenantId)
    {
        var prefix = SafeSegment(tenantId) + "/";

        return relativePath.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string SafeSegment(string segment)
    {
        var safe = new string(segment
            .Where(character => char.IsLetterOrDigit(character) || character is '-' or '_' or '.')
            .ToArray());

        // A segment of dots would resolve to the parent directory. Rejecting it here means the
        // path check below never has to be the only line of defence.
        return safe.Trim('.').Length == 0 ? "unnamed" : safe;
    }
}
