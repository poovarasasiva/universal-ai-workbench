namespace UniversalAIWorkbench.Application.Storage;

/// <summary>
/// Where an uploaded file is kept.
///
/// Declared in Application rather than beside its local-disk adapter. A port declared by one of its
/// adapters is not a port: substituting Blob Storage meant referencing the Infrastructure project,
/// so the layer that says what the platform needs depended on one particular way of providing it.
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
