# The Azure profile

Moving this platform to Azure is a configuration change. No business logic, no workflow, no
capability and no endpoint asks which provider is in use.

| Port | Local (free) | Azure |
|---|---|---|
| `IChatClient` / `IEmbeddingGenerator` | Ollama | Azure OpenAI |
| `IVectorStore` | Qdrant | Azure AI Search |
| `IDocumentStorage` | Local disk | Blob Storage |
| Secrets | user secrets / env | Key Vault (as a configuration source) |
| Telemetry | OTLP collector | Application Insights (as an OTel exporter) |
| Identity | local dev token issuer | Entra ID |

## What actually switches

Three settings, read once at registration:

```jsonc
"AI":        { "Provider": "AzureOpenAI" },
"Rag":       { "VectorStore": "AzureAISearch" },
"Documents": { "Storage": "AzureBlobStorage" }
```

They are independent on purpose. Azure AI Search with local disk is a real deployment shape — a
migration in progress, or a deployment that wants managed search without moving its files — and a
single "cloud mode" flag could not express it.

An unrecognised value **fails at startup**, naming the key, the value and the valid options. That is
the opposite of what `Research:Provider` does, and the asymmetry is deliberate: an unrecognised
search provider means no web search, which is a visible absence, while an unrecognised vector store
falling back to Qdrant would mean silently querying an empty local store. What an operator sees then
is retrieval that finds nothing, which reads as poor RAG rather than as a typo.

## Authentication

Managed identity everywhere, by default. It is the only arrangement with no secret to rotate, leak
or commit — the platform hands the process a token because of what it is, not because of what it
knows.

One `AzureCredentialFactory` builds the credential for every adapter, so they share a token cache.
Several `DefaultAzureCredential` instances mean several caches and several trips to the identity
endpoint for the same token.

Interactive credentials are excluded. A server process must never sit waiting on a device-code
prompt nobody is watching: the failure mode is a request that hangs rather than one that fails,
which is harder to diagnose and impossible to alert on. Azure CLI sign-in is left enabled so a
developer can run against real services without a key.

Keys remain supported (`ApiKey`, `ConnectionString`) for environments where managed identity is not
available — a build agent, or a local run against real storage.

### Role assignments needed

| Service | Role |
|---|---|
| Azure OpenAI | Cognitive Services OpenAI User |
| Azure AI Search | Search Index Data Contributor, Search Service Contributor (to create the index) |
| Blob Storage | Storage Blob Data Contributor |
| Key Vault | Key Vault Secrets User |

## Secrets

Key Vault is added as a **configuration source**, before anything reads configuration. Nothing in
the codebase knows a vault exists: `AI:AzureOpenAI:ApiKey` reads the same whether it came from Key
Vault, an environment variable, or user secrets on a laptop. That is what keeps every component
testable without a cloud dependency, and what stops the cloud profile from becoming a second code
path.

Secret names map `--` to `:`, because `:` is not legal in a Key Vault secret name:

```
AI--AzureOpenAI--ApiKey        ->  AI:AzureOpenAI:ApiKey
Azure--Monitor--ConnectionString  ->  Azure:Monitor:ConnectionString
ConnectionStrings--Postgres    ->  ConnectionStrings:Postgres
```

Startup logs the vault's host and nothing else — never a secret name, never a value. A secret name
is a small disclosure on its own: it says what this deployment holds.

`appsettings.Azure.json` contains **no secrets** and none may be added to it. It holds endpoints and
names, which are not secrets but do identify a deployment, so replace the placeholders rather than
committing real ones.

## Azure AI Search

The adapter answers exactly the question the Qdrant one answers: nearest chunks, filtered by tenant
and embedding version. Lexical scoring and reciprocal-rank fusion stay in the `Retriever`, over the
candidates this returns — so retrieval behaviour does not change with the provider.

Azure AI Search can do hybrid search itself and is **deliberately not asked to**. Its hybrid results
are scored by RRF, on a scale unrelated to cosine similarity, so switching provider would silently
change what the configured `ScoreThreshold` means — a retrieval-quality change arriving disguised as
a configuration change. Two adapters that return the same kind of number are worth more than using
every feature of one of them.

The index is created if absent and otherwise left alone. Changing a live index's fields in place is
how a deployment ends up with documents written under two schemas, and the service rejects most
field changes anyway. A schema change means a new index name and a re-index — an operator's
decision, not something a startup path does to a production index on its own.

`EmbeddingDimensions` must match the deployed embedding model. A mismatch is rejected when the index
is created, which is the good case; the bad case is an index created at the wrong width that returns
nothing and looks like poor retrieval.

**Difference from Qdrant, not hidden by the port:** there is no delete-by-query, so removing a
document version reads the keys first and then deletes them — two round trips where Qdrant needs
one.

## Blob Storage

One container; tenants are separated by blob name prefix, exactly as the local adapter separates
them by directory. A container per tenant was rejected: it makes provisioning a tenant an
infrastructure operation, and Azure caps containers per account. Neither is the access control
anyway — authorization happens long before anything reaches storage.

Blobs are uploaded as `application/octet-stream` regardless of what was declared. The declared
content type came from the caller, and echoing it back on a blob a browser might later be pointed at
is how a stored file gets served as something executable.

`CreateIfNotExists` passes `PublicAccessType.None` explicitly. The default varies with account
configuration, and a container that turns out to be publicly readable is the worst outcome available
to that class.

## Observability

Application Insights is an **OpenTelemetry exporter**, not a second SDK. The Application Insights
SDK alongside OTel would mean two instrumentation stacks collecting the same spans and agreeing only
by coincidence. As an exporter it is a destination for telemetry that is already being produced, so
local and cloud observe exactly the same things and differ only in where it goes.

`Serilog` overrides `Azure` to `Warning`. Azure SDK request logging includes URLs and headers, and
at `Information` a request log becomes a slow, expensive record of every call made.

## Defects found while building this

**A tenant could be read across.** `IDocumentStorage.OpenAsync` took only a storage URI, so an
adapter could check that a path stayed inside its own root or container while saying nothing about
whose files were inside it. Writing the Blob adapter made it concrete: `System.Uri` normalises
`acme/../contoso/secret.pdf` to `contoso/secret.pdf` **before any check runs**, so the `..` guard
never fires and what comes out is not a malformed name — it is a valid one belonging to somebody
else. A traversal that defeats itself and lands somewhere real is worse than one that fails.

The port now takes the caller's tenant and both adapters enforce the prefix. The percent-encoded
form (`%2e%2e%2f`) is still caught separately, because unescaping happens before that check rather
than after.

**`/health` threw instead of reporting.** The Qdrant health check was registered unconditionally and
takes a `QdrantClient`, which is not registered when Azure AI Search is selected — so the first
start under the Azure adapters answered `/health` with an unresolvable-service exception. A health
endpoint that throws is worse than one reporting unhealthy: it looks like the application is broken
in some unrelated way. The check is now matched to the configured store, with an Azure AI Search
equivalent that reports a missing index as Degraded rather than Unhealthy — the service is reachable
and the index is created on first ingest.

**A package conflict that looked like a namespace bug.** `Azure.Search.Documents 12.0.0` pulls an
`Azure.Core` that now carries the identity types, so `DefaultAzureCredential` existed in two
assemblies at once. It first looked like the local `Infrastructure.Azure` namespace shadowing the
SDK root — which was also true and worth fixing, hence `Infrastructure.Cloud` — but the actual fix
was `Azure.Identity 1.21.0`, whose newer line type-forwards into `Azure.Core`.

## What is verified, and what is not

Verified locally, on this machine:

- The registration switch: provider chosen by configuration alone, each choice independent, the
  local stack as the default, an unknown name refused with a message naming the options, and no
  Qdrant client registered when Qdrant is not in use.
- The application **starts** with the Azure adapters selected, and `/health` reports properly
  rather than throwing — `azure-ai-search: Unhealthy` against a nonexistent endpoint, with postgres
  and ollama healthy.
- `AzureAISearchVectorStore` is constructed and reached on the retrieval path: a knowledge search
  fails at `DefaultAzureCredential` unable to obtain a token, which is exactly where a machine with
  no Azure identity should fail.
- Key Vault is wired and attempted at startup: booting the profile with its placeholder vault host
  fails resolving that host.
- Blob naming and tenant-prefix rules, including the `Uri` normalisation finding above.

**Not verified, and it would be dishonest to claim otherwise.** Nothing here has run against a real
Azure subscription. Index creation, vector upsert and query, blob upload and download, Key Vault
secret resolution, Entra ID token validation and Application Insights ingestion are all written
against the SDK contracts and unexercised. Anyone deploying this should treat the first run as the
real test, starting with `/health/ready` and one document ingest.
