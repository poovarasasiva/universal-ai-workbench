using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Configuration;

/// <summary>
/// Which implementation backs the vector store. Selected once, at registration.
/// </summary>
public enum VectorStoreProvider
{
    /// <summary>Qdrant in a container. The free local profile.</summary>
    Qdrant = 0,

    AzureAISearch = 1
}

/// <summary>Which implementation backs document file storage.</summary>
public enum DocumentStorageProvider
{
    /// <summary>Local disk under a per-tenant directory. The free local profile.</summary>
    LocalDisk = 0,

    AzureBlobStorage = 1
}

/// <summary>
/// Azure service configuration, read only when a provider setting selects one of them.
///
/// Every service here is optional and inert until chosen. Binding this section on a local
/// deployment costs nothing and configures nothing, which is what keeps the cloud path from
/// leaking into the local one.
///
/// No secret in this class has a default. A credential with a default is a credential that works
/// by accident somewhere it was never meant to.
/// </summary>
public sealed class AzureOptions
{
    public const string SectionName = "Azure";

    public AzureSearchOptions Search { get; set; } = new();

    public AzureStorageOptions Storage { get; set; } = new();

    public AzureKeyVaultOptions KeyVault { get; set; } = new();

    public AzureMonitorOptions Monitor { get; set; } = new();
}

/// <summary>
/// Azure AI Search, backing <c>IVectorStore</c>.
///
/// Only the vector half of retrieval is served from here. Lexical scoring and reciprocal-rank
/// fusion happen in the Retriever, over the candidates this returns - so this adapter answers
/// exactly the same question the Qdrant one does, and the retrieval behaviour does not change with
/// the provider. Azure AI Search can do hybrid search itself, and deliberately is not asked to:
/// its hybrid scores are RRF outputs on a different scale, which would silently change what the
/// configured score threshold means.
/// </summary>
public sealed class AzureSearchOptions
{
    /// <summary>e.g. https://my-service.search.windows.net</summary>
    public string? Endpoint { get; set; }

    [StringLength(128, MinimumLength = 2)]
    public string IndexName { get; set; } = "workbench-chunks";

    /// <summary>
    /// Admin key. Leave empty to authenticate as the deployment's managed identity, which is the
    /// default and the better option - there is no key to rotate, leak, or commit.
    /// </summary>
    public string? ApiKey { get; set; }

    public bool UseManagedIdentity { get; set; } = true;
}

/// <summary>Azure Blob Storage, backing <c>IDocumentStorage</c>.</summary>
public sealed class AzureStorageOptions
{
    /// <summary>e.g. https://myaccount.blob.core.windows.net</summary>
    public string? BlobEndpoint { get; set; }

    /// <summary>
    /// One container; tenants are separated by blob name prefix, exactly as the local adapter
    /// separates them by directory.
    ///
    /// A container per tenant was considered and rejected: it makes provisioning a tenant an
    /// infrastructure operation, and Azure caps containers per account. Neither is the access
    /// control anyway - authorization happens before anything reaches storage.
    /// </summary>
    [StringLength(63, MinimumLength = 3)]
    public string ContainerName { get; set; } = "documents";

    /// <summary>Leave empty to use managed identity. A connection string carries an account key.</summary>
    public string? ConnectionString { get; set; }

    public bool UseManagedIdentity { get; set; } = true;
}

/// <summary>
/// Key Vault as a configuration source.
///
/// Secrets arrive as configuration rather than through a client the application calls, so nothing
/// in the codebase knows a secret came from a vault. That is the point: the same code reads
/// <c>AI:AzureOpenAI:ApiKey</c> whether it came from a vault, an environment variable, or user
/// secrets on a laptop, and no component needs a Key Vault dependency to be testable.
///
/// Names map with "--" for ":", so the secret <c>AI--AzureOpenAI--ApiKey</c> becomes
/// <c>AI:AzureOpenAI:ApiKey</c>.
/// </summary>
public sealed class AzureKeyVaultOptions
{
    /// <summary>e.g. https://my-vault.vault.azure.net/. Empty disables the source entirely.</summary>
    public string? Uri { get; set; }

    /// <summary>
    /// How often secrets are re-read. Null never reloads.
    ///
    /// A rotated secret should take effect without a deployment, but polling a vault is a billed
    /// operation on a timer, so this is measured in minutes rather than seconds.
    /// </summary>
    [Range(1, 1440)]
    public int? ReloadIntervalMinutes { get; set; } = 60;
}

/// <summary>Application Insights, as an OpenTelemetry exporter rather than a second SDK.</summary>
public sealed class AzureMonitorOptions
{
    /// <summary>
    /// Connection string for the Application Insights resource. Empty disables the exporter.
    ///
    /// This is a secret: it carries the instrumentation key. It belongs in Key Vault or an
    /// environment variable, never in a committed settings file.
    /// </summary>
    public string? ConnectionString { get; set; }
}
