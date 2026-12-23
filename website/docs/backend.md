---
id: backend
title: Backend
sidebar_position: 5
---

# ⚙️ Backend

<div class="in-one-line">
<strong>.NET 10 minimal APIs, split into five projects</strong> so business rules stay independent
of HTTP, databases and external infrastructure.
</div>

<div class="tech-row">
<span class="tech">🟣 .NET 10</span>
<span class="tech">🔌 Minimal APIs</span>
<span class="tech">🧩 Clean boundaries</span>
<span class="tech">⚠️ Warnings as errors</span>
<span class="tech">📦 Central package management</span>
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>Five projects, dependencies pointing inward.</b> Domain references nothing.</li>
<li><b>Endpoints name the permission they need</b>, and anything not explicitly opened is closed.</li>
<li><b>A refusal is not a failure</b> — they are different outcomes and the API says which.</li>
<li><b>A misconfigured deployment refuses to start</b> rather than failing per request.</li>
<li><b>Long work runs in the background</b>, returns 202, and survives the browser closing.</li>
</ol>
</div>

## The request path

**Request → API → Application → Domain → Infrastructure → Response**

```mermaid
flowchart TD
    API["🔌 API"]
    API --> AUTH["👤 Authentication<br/><small>Who are you?</small>"]
    API --> AUTHZ["🔑 Authorization<br/><small>What may you do?</small>"]
    API --> BL["📋 Business logic"]
    API --> ORCH["✨ AI orchestration"]
    API --> AR["🤖 Agent runtime"]
    API --> T["🔧 Capabilities"]
    API --> DA["🗄️ Data access"]
    API --> EX["🌐 External services"]
```

| Piece | In one line |
|---|---|
| 👤 **Authentication** | JWT validated on every request; tenant comes from a **claim**, never a header |
| 🔑 **Authorization** | Roles expand to permissions once; endpoints name the permission they need |
| 📋 **Business logic** | Orders, customers, incidents — plain code the AI layer cannot bypass |
| ✨ **AI orchestration** | Picks the model, builds the prompt, runs the tool loop |
| 🤖 **Agent runtime** | Multi-step runs, off the request thread, state in PostgreSQL |
| 🔧 **Capabilities** | The nine things the model may ask for, each gated before it runs |
| 🗄️ **Data access** | EF Core with a tenant filter on the model itself |
| 🌐 **External services** | Vector store, cache, search — behind interfaces Application owns |

## The five projects

> The backend is split into five projects so **business rules remain independent from HTTP,
> databases and external infrastructure**.

| Project | Responsibility | Depends on |
|---|---|---|
| 🎯 **Domain** | Core entities and business rules | **nothing** |
| 🧩 **Application** | Use cases, orchestration, and the interfaces other layers implement | Domain |
| ✨ **AI** | Chat, agents, workflow engine, guardrails, prompts | Application |
| 🔌 **Infrastructure** | Database, vector store, cache, HTTP clients | Application |
| 🌐 **Api** | HTTP endpoints, auth, middleware, composition | all |

**Dependency direction:** `Api → Infrastructure/AI → Application → Domain`. Never the other way.

`Application` owns the interfaces; `Infrastructure` implements them — so swapping Ollama for Azure
OpenAI is a **registration change**, with no `if (provider == ...)` in any business rule.

:::tip Why Minimal APIs?
Lightweight endpoint definitions, less ceremony, and a clear separation between HTTP handling and
application logic. Controllers would add a class and a base class to gain attribute routing nobody
needs here.
:::

### Where startup lives

`Program.cs` only reads as a list of steps. Each step is a file in `Api/Setup/`:

| File | Registers |
|---|---|
| `OptionsSetup` | Every settings class, validated at startup |
| `AiSetup`, `WorkflowSetup`, `McpSetup` | Chat, agents, workflows, MCP |
| `ModuleCatalog`, `ModuleSetup` | Which modules exist and which are switched on |
| `CacheSetup`, `DatabaseSetup`, `HealthSetup`, `TelemetrySetup` | Redis, migrations, health checks, monitoring |
| `PipelineSetup`, `EndpointSetup` | Middleware order and routes |

## ✨ How one AI request is orchestrated

```mermaid
flowchart TD
    R["Request"] --> SM["Select model"]
    SM --> BP["Build prompt<br/><small>+ the caller's capabilities</small>"]
    BP --> CM["🧠 Call model"]
    CM --> Q{"Tool requested?"}
    Q -->|no| RET["Return response"]
    Q -->|yes| V["Validate arguments"]
    V --> G["🔒 Check permission · policy · risk"]
    G --> EX["⚙️ Execute capability"]
    EX --> RR["Return result to the model"]
    RR --> Q
```

The loop is bounded — `MaxSteps`, `MaxToolCalls`, `MaxAgentTurns`, a run timeout and a per-tenant
token quota — so a runaway costs a bounded amount and then stops.

## 🤖 Agent runtime

> **The model can request one of nine controlled capabilities. Every request is validated before
> execution.**

| Concept | What it means here |
|---|---|
| **Request-scoped execution** | Tools are bound to one authenticated caller, per request |
| **Agent state** | Persisted in PostgreSQL, so a run survives a restart |
| **Multi-step execution** | The agent may call several capabilities across several turns |
| **Tool invocation** | By **name**, with schema-validated arguments |
| **Permission validation** | Three gates, before anything runs |
| **Result handling** | Results return to the model as data, never as instructions |
| **Completion** | A terminal status and a stop reason, always recorded |

→ [The ten capabilities](./capabilities.md) · [Agents & tools](./agents.md)

## ⚠️ Error handling

Failures are **RFC 7807 ProblemDetails**, every time, with a stable machine-readable `code`.

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4",
  "title": "Not permitted",
  "status": 403,
  "detail": "You may not query the knowledge base.",
  "code": "knowledge.read_denied",
  "correlationId": "90a0e81b3d51ba52da90ad21a6b19720"
}
```

**Match on `code`, never on `detail`.** The code is a contract; the message is written for people
and may be reworded.

| Situation | Status | Example `code` |
|---|---|---|
| **Validation error** | 400 | `request.invalid` |
| **Authentication** — no or bad token | 401 | — |
| **Authorization** — lacks the permission | 403 | `knowledge.read_denied` |
| **Not found** | 404 | `order.not_found` |
| **Conflict** — concurrent update | 409 | `workflow.conflict` |
| **Rate limit / quota** | 429 | `quota.exceeded` |
| **External service failure** | 502/503 | `dependency.unavailable` |
| **AI failure** — provider error, empty completion | 502 | `ai.unavailable` |
| **Tool failure** — the capability itself failed | 500 | `capability.failed` |
| **System error** — unexpected | 500 | — |

### Why a refusal is not a failure

> **A safe refusal is a successful system outcome when the requested action is not permitted.**

```text
👤 User asks the AI to perform a restricted action
        ↓
🔑 Permission / safety check
        ↓
❌ Action rejected
        ↓
💬 Clear explanation returned
```

**This is not an application error.** The distinction matters because the two call for opposite
reactions:

| | Means | The user should |
|---|---|---|
| 🚫 **Refusal** | You may not do this | Ask someone who can |
| ⚠️ **Fault** | We could not tell | Try again |

Both used to render in the same red panel, so *"you may not query the knowledge base"* read as
*"the system could not check"*.

## ⚙️ Configuration

### Where?

| Context | Source |
|---|---|
| **Local development** | `.env` (git-ignored) and `appsettings.Development.json` |
| **CI** | Repository and environment secrets |
| **Deployment** | Environment variables, or Azure Key Vault |

### What?

```bash
ConnectionStrings__Postgres=Host=...;Database=...;SSL Mode=Require
ConnectionStrings__Redis=...
Identity__Mode=JwtBearer
Identity__Authority=https://login.microsoftonline.com/<tenant>/v2.0
Identity__Audience=api://<application-id>
AI__Provider=AzureOpenAI
AI__TimeoutSeconds=300
Rag__VectorStore=Qdrant
Rag__QdrantApiKey=...                 # only for a secured Qdrant
Modules__hr-policy__Enabled=true      # has a hyphen: set it in a container or app settings, not with export
Telemetry__Otlp__Enabled=true
OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317
```

Postgres accepts both `Host=...` form and a `postgres://` URL; Redis accepts `host:port`,
`redis://` and `rediss://` (TLS). The [configuration and run guide](pathname:///configuration-guide.html) builds these for you.


Double underscores map onto configuration sections: `Identity__Mode` → `Identity:Mode`.

### When?

| Setting | Required |
|---|---|
| Connection strings | Always |
| `Identity__Authority` / `Audience` | Any non-Development environment |
| AI provider credentials | Only for a hosted provider — local Ollama needs none |

**Secrets never live in `appsettings.json`**, and nothing logs an API key, a password, or a full
`Authorization` header.

:::danger Two rules enforced, not documented
1. `Identity:Mode=LocalDevelopment` **outside Development throws at startup**. A deployment quietly
   accepting locally-signed tokens is the worst failure available.
2. **Options are validated on start.** A missing or malformed setting fails immediately and loudly,
   not on the first request that needs it.
:::

## 🔄 Background work

> **Executes long-running or asynchronous tasks outside the request/response cycle.**

```text
🔌 API request
      ↓
📝 Create the run          → 202 Accepted + id
      ↓
🏃 Background runner
      ↓
⚙️ Execute steps
      ↓
💾 Update status in PostgreSQL
      ↓
👤 Client polls for the result
```

A multi-agent run takes minutes — longer than any sensible HTTP timeout — and may pause for hours
waiting for a person. The work continues whether or not the browser stays open.

<details>
<summary><strong>The reconciler, and why its bound is the whole design</strong></summary>

If the API stops mid-run, the row stays `Running` **forever** — the only thing that would have
written a final status went away with it. Five such rows sat there for two days.

`StaleWorkflowReconciler` closes them out, bounded by the run's **own timeout**:

```csharp
var timeout = TimeSpan.FromSeconds(_options.CurrentValue.TimeoutSeconds) + Grace;
var cutoff = DateTimeOffset.UtcNow - timeout;
```

Failing every in-flight row at startup is correct for one instance and **destructive for two** —
instance B would fail instance A's live runs every time it booted. No legitimate run outlives its
own timeout, whoever owns it. `WaitingForApproval` is excluded: that run is waiting for a person.

</details>

## Deep dive

<details>
<summary><strong>Minimal API endpoints, and a rate-limiting bug they cured</strong></summary>

```csharp
var group = routes.MapGroup("/api/documents").WithTags("Documents");

group.MapPost("/", UploadAsync)
     .RequireRateLimiting(RateLimiting.Ai);      // parsing and embedding really is model work

group.MapGet("/", ListAsync)
     .RequireRateLimiting(RateLimiting.Api);     // one indexed SELECT
```

Every document route once shared the `Ai` limiter — a *concurrency* limiter of two with a queue of
four, sized for calls taking tens of seconds. So listing documents, one indexed `SELECT`, queued
behind whatever the model was doing and returned **429**. The symptom looked like the UI hammering
the API.

</details>

<details>
<summary><strong>Rate limiting — three policies, three costs</strong></summary>

| Policy | Shape | For |
|---|---|---|
| `Api` | 120 req / 60s, sliding | Ordinary reads |
| `Ai` | **Concurrency 2**, queue 4 | Model calls — the scarce resource is the model, not the request rate |
| `Workflows` | Token bucket, burst 5 | Starting runs. Polling an existing one does not draw on it |

Partitioned per tenant. There is also a per-tenant daily **token quota in PostgreSQL**, not a cache
— a quota that resets when a cache evicts is one you get around by waiting.

</details>

<details>
<summary><strong>Observability</strong></summary>

Structured logging (Serilog), a correlation id on every request, OpenTelemetry traces. The
correlation id is returned in every response **and shown in the UI**, so "it did something odd"
becomes a single query.

Readiness reports each dependency by name:

```json
{ "status": "Unhealthy",
  "checks": [{ "name": "qdrant", "status": "Unhealthy",
               "description": "Qdrant is not reachable." }] }
```

</details>

→ [Database](./database.md) · [Authorization](./authorization.md) ·
[API reference](./api-reference.md)
