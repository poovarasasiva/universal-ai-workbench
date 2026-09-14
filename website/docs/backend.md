---
id: backend
title: Backend
sidebar_position: 5
---

# ⚙️ Backend

<div class="in-one-line">
<strong>.NET 10, minimal APIs, four class libraries behind one host.</strong> Warnings are errors,
package versions live in one file, and a misconfigured deployment refuses to start.
</div>

## The shape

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
| 🔧 **Capabilities** | The 9 things the model may ask for, each gated before it runs |
| 🗄️ **Data access** | EF Core with a tenant filter on the model itself |
| 🌐 **External services** | Qdrant, Redis, search — behind interfaces the Application layer owns |

## The five projects

| Project | Holds | Depends on |
|---|---|---|
| **Domain** | Entities, `Result<T>`/`Error`, permissions, risk levels | **nothing** |
| **Application** | Capabilities, policy, and the **ports** other layers implement | Domain |
| **AI** | Chat, agents, workflow engine, guardrails, prompts | Application |
| **Infrastructure** | EF Core, Qdrant, Redis, storage, HTTP clients | Application |
| **Api** | Endpoints, auth, rate limiting, middleware, hosted services | all |

`Application` owns the interfaces; `Infrastructure` implements them. Swapping Ollama for Azure
OpenAI is a **registration change** — there is no `if (provider == ...)` in any business rule.

## Level 2 — developer deep dive

<details>
<summary><strong>Minimal APIs instead of controllers</strong></summary>

```csharp
var group = routes.MapGroup("/api/documents").WithTags("Documents");

group.MapPost("/", UploadAsync)
     .RequireRateLimiting(RateLimiting.Ai);      // parsing and embedding really is model work

group.MapGet("/", ListAsync)
     .RequireRateLimiting(RateLimiting.Api);     // one indexed SELECT
```

Controllers would add a class and a base class to gain attribute routing nobody needs. The
dependencies are parameters and the whole surface of an endpoint is one method.

**A bug this shape cured.** Every document route once shared the `Ai` limiter — a *concurrency*
limiter of two with a queue of four, sized for model calls taking tens of seconds. So listing
documents, one indexed `SELECT`, queued behind whatever the model was doing and returned **429**.
The symptom looked like the UI hammering the API. The fix is visible above: the limit sits on the
route it describes, not on the group.

</details>

<details>
<summary><strong>Errors — and why a refusal is not a failure</strong></summary>

`Result<T>` for expected outcomes, exceptions for faults.

```csharp
public sealed record Error(string Code, string Message, ErrorKind Kind)
{
    public static Error NotFound(string code, string message) => new(code, message, ErrorKind.NotFound);
    public static Error Forbidden(string code, string message) => new(code, message, ErrorKind.Forbidden);
}
```

At the edge an `Error` becomes RFC 7807 ProblemDetails with a **stable machine-readable `code`**
and a correlation id. The frontend keys behaviour off `code`, never message text.

| | Means | The user should |
|---|---|---|
| **Refusal** (`knowledge.read_denied`) | You may not do this | Ask someone who can |
| **Fault** (timeout, 503) | We could not tell | Try again |

Both used to render in the same red panel, so "you may not query the knowledge base" read as "the
system could not check". They call for opposite reactions.

</details>

<details>
<summary><strong>Configuration that fails loudly</strong></summary>

```csharp
services.AddOptions<WorkbenchIdentityOptions>()
    .Bind(configuration.GetSection(WorkbenchIdentityOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
```

A misconfigured deployment **fails to start** rather than coming up and failing per request. The
clearest case: `Identity:Mode = LocalDevelopment` outside Development throws at startup, because a
deployment quietly accepting locally-signed tokens is the worst possible failure mode.

Secrets never live in `appsettings.json` — locally `.env` (git-ignored), in a deployment
environment variables or Key Vault. Nothing logs an API key, a password, or a full `Authorization`
header.

</details>

<details>
<summary><strong>Background work, and the bug behind each hosted service</strong></summary>

**`BackgroundWorkflowRunner`** runs workflows off the request thread. A multi-agent run takes
minutes — longer than any sensible HTTP timeout — so starting one returns `202 Accepted` with an
id and continues whether or not the browser stays open.

**`StaleWorkflowReconciler`** closes out runs whose process died. If the API stops mid-run the row
stays `Running` forever, because the only thing that would have written a final status went away
with it. Five such rows sat there for two days before the run list made them visible.

```csharp
var timeout = TimeSpan.FromSeconds(_options.CurrentValue.TimeoutSeconds) + Grace;
var cutoff = DateTimeOffset.UtcNow - timeout;
```

Failing every in-flight row at startup is correct for one instance and destructive for two:
instance B would fail instance A's live runs every time it booted. No legitimate run outlives its
own timeout, whoever owns it. `WaitingForApproval` is excluded — that run is waiting for a person.

</details>

<details>
<summary><strong>Rate limiting — three policies, three costs</strong></summary>

| Policy | Shape | For |
|---|---|---|
| `Api` | 120 req / 60s, sliding | Ordinary reads |
| `Ai` | **Concurrency 2**, queue 4 | Model calls — the scarce resource is the model, not the request rate |
| `Workflows` | Token bucket, burst 5 | Starting runs. Polling an existing one does not draw on it |

Partitioned per tenant. There is also a per-tenant daily **token quota in PostgreSQL**, not a
cache — a quota that resets when a cache evicts is one you get around by waiting.

</details>

<details>
<summary><strong>Observability</strong></summary>

Structured logging (Serilog), a correlation id on every request, OpenTelemetry traces. The
correlation id is returned in every response **and shown in the UI**, so "it did something odd"
becomes a single query.

Health is split, and readiness reports each dependency by name:

```json
{ "status": "Unhealthy",
  "checks": [ { "name": "qdrant", "status": "Unhealthy",
                "description": "Qdrant is not reachable." } ] }
```

Readiness only checks what this deployment actually uses — registering a Qdrant check
unconditionally once made `/health` throw under the Azure profile.

</details>

## Next

<div class="cards">
<div class="card-tile"><div class="tile-title">🗄️ <a href="/database">Database</a></div><p>Schema, tenant filters, migrations.</p></div>
<div class="card-tile"><div class="tile-title">🔑 <a href="/authorization">Authorization</a></div><p>The three gates in detail.</p></div>
<div class="card-tile"><div class="tile-title">🔌 <a href="/api-reference">API reference</a></div><p>Every endpoint and its permission.</p></div>
</div>
