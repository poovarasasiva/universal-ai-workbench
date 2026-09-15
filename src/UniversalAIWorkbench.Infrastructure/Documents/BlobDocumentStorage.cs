using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Storage;
using UniversalAIWorkbench.Infrastructure.Cloud;

namespace UniversalAIWorkbench.Infrastructure.Documents;

/// <summary>
/// Azure Blob Storage behind <c>IDocumentStorage</c>.
///
/// Tenants are separated by blob name prefix, the same way the local adapter separates them by
/// directory, and for the same reason: it is containment, not access control. Authorization has
/// already happened by the time anything reaches storage. The prefix means a bug in name handling
/// cannot reach another tenant's files even so.
///
/// The names themselves are produced by <c>SafeFileName</c> before they arrive, so they carry no
/// traversal, no control characters and no reserved device names. This adapter checks the prefix
/// again on the way out anyway - a stored URI is data that has been to a database and back, and
/// the round trip is exactly when something stops being trustworthy.
/// </summary>
public sealed class BlobDocumentStorage : IDocumentStorage
{
    private readonly BlobContainerClient _container;
    private readonly ILogger<BlobDocumentStorage> _logger;

    public BlobDocumentStorage(
        IOptions<AzureOptions> options,
        AzureCredentialFactory credentials,
        ILogger<BlobDocumentStorage> logger)
    {
        _logger = logger;
        var storage = options.Value.Storage;

        if (storage.UseManagedIdentity || string.IsNullOrWhiteSpace(storage.ConnectionString))
        {
            if (string.IsNullOrWhiteSpace(storage.BlobEndpoint))
            {
                // At construction, so a misconfigured deployment fails to start rather than
                // failing on the first upload - by which point a user is watching.
                throw new InvalidOperationException(
                    "Azure:Storage:BlobEndpoint must be set when Documents:Storage is AzureBlobStorage "
                    + "and managed identity is in use.");
            }

            var service = new BlobServiceClient(new Uri(storage.BlobEndpoint), credentials.Create());
            _container = service.GetBlobContainerClient(storage.ContainerName);
        }
        else
        {
            // A connection string carries an account key, which is why it is the fallback rather
            // than the default. It exists for environments where managed identity is not available
            // - a build agent, or a local run against real storage.
            var service = new BlobServiceClient(storage.ConnectionString);
            _container = service.GetBlobContainerClient(storage.ContainerName);
        }
    }

    public async Task<string> StoreAsync(
        string tenantId, string fileName, Stream content, CancellationToken cancellationToken)
    {
        // Created on demand rather than assumed. The alternative is that the first upload to a new
        // deployment fails on a container nobody remembered to create.
        //
        // PublicAccessType.None explicitly: the default differs by account configuration, and a
        // container that turns out to be publicly readable is the single worst outcome available
        // to this class.
        await _container
            .CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var blobName = BlobName(tenantId, fileName);
        var blob = _container.GetBlobClient(blobName);

        await blob.UploadAsync(
                content,
                new BlobUploadOptions
                {
                    // Uploaded as a generic binary. The declared content type came from the
                    // caller, and echoing it back on a blob that a browser might later be pointed
                    // at is how a stored file gets served as something executable.
                    HttpHeaders = new BlobHttpHeaders { ContentType = "application/octet-stream" }
                },
                cancellationToken)
            .ConfigureAwait(false);

        _logger.LogInformation("Stored {BlobName} ({Length} bytes).", blobName, content.Length);

        return blob.Uri.ToString();
    }

    public async Task<Stream?> OpenAsync(
        string tenantId, string storageUri, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(storageUri, UriKind.Absolute, out var uri))
        {
            return null;
        }

        // Opened by name within this container, never by the stored URI's host.
        //
        // A URI read back from the database is data, and if it named the host to contact then a
        // row someone edited would tell this process where to fetch from. Taking only the name
        // means the destination is always the configured container.
        var name = BlobNameFrom(uri);

        if (name is null)
        {
            _logger.LogWarning("A stored URI did not point into the configured container; refusing to read it.");
            return null;
        }

        // The check the "..' guard cannot make. System.Uri normalises "acme/../contoso/x.pdf"
        // before anything here sees it, so what arrives is an ordinary name that happens to belong
        // to somebody else. Only comparing against the caller's tenant catches that.
        if (!BlobNaming.BelongsToTenant(name, tenantId))
        {
            _logger.LogError(
                "A stored URI named a blob outside tenant {TenantId}; refusing to read it.", tenantId);

            return null;
        }

        var blob = _container.GetBlobClient(name);

        try
        {
            var response = await blob.DownloadStreamingAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            return response.Value.Content;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // A missing file is an ordinary outcome - a version deleted out of band, a restore that
            // has not finished - and the caller handles null.
            return null;
        }
    }

    private static string BlobName(string tenantId, string fileName) =>
        BlobNaming.ForTenant(tenantId, fileName);

    private string? BlobNameFrom(Uri uri) => BlobNaming.FromUri(uri, _container.Name);
}

/// <summary>
/// Blob name construction and the checks on the way back.
///
/// A separate class because this is the part with rules rather than the part with a network call,
/// and rules are worth testing without a storage account.
/// </summary>
public static class BlobNaming
{
    public static string ForTenant(string tenantId, string fileName) =>
        $"{SanitiseTenant(tenantId)}/{fileName}";

    /// <summary>
    /// Extracts the blob name from a stored URI, or null when it does not name a blob in the
    /// given container.
    ///
    /// A URI read back from the database is data. If the adapter contacted the host that URI
    /// names, a row someone edited would tell this process where to fetch from - so only the name
    /// is taken, and the destination is always the configured container.
    /// </summary>
    public static string? FromUri(Uri uri, string containerName)
    {
        var containerPath = $"/{containerName}/";
        var path = uri.AbsolutePath;

        if (!path.StartsWith(containerPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var name = Uri.UnescapeDataString(path[containerPath.Length..]);

        // Unescaped before the check, not after: "%2e%2e%2f" is "../" and a check that ran first
        // would pass it through. Blob storage is a flat namespace and treats ".." as a literal
        // segment, so this cannot escape the container - but it can cross tenants inside it, which
        // is what the prefix exists to prevent.
        return name.Length == 0 || name.Contains("..", StringComparison.Ordinal) ? null : name;
    }

    /// <summary>
    /// Reduces a tenant id to characters that are safe in a blob name.
    ///
    /// Tenant ids come from a validated token claim rather than from user input, so this is a
    /// second line rather than the control. It is here because the prefix is the only thing
    /// separating tenants in a shared container, and "the input is already trustworthy" is a
    /// property that quietly stops being true.
    /// </summary>
    /// <summary>Whether a blob name sits under this tenant's prefix.</summary>
    public static bool BelongsToTenant(string blobName, string tenantId) =>
        blobName.StartsWith(SanitiseTenant(tenantId) + "/", StringComparison.Ordinal);

    public static string SanitiseTenant(string tenantId)
    {
        var safe = new string(tenantId
            .Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            .Take(64)
            .ToArray());

        return safe.Length == 0 ? "unknown" : safe;
    }
}
