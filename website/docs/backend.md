---
id: backend
title: Backend
sidebar_position: 5
---

# Backend

.NET 10, minimal APIs, four class libraries behind one host. `TreatWarningsAsErrors` is on, and
central package management keeps versions in one file.

## Projects

| Project | Holds | Depends on |
|---|---|---|
| **Domain** | Entities, `Result<T>`/`Error`, permissions, risk levels | nothing |
| **Application** | Capabilities, policy evaluation, activity, and the **ports** other layers implement | Domain |
| **AI** | Chat, agents, workflow engine, guardrails, prompts | Application, Domain |
| **Infrastructure** | EF Core, Qdrant, Mongo, Redis, document storage, HTTP clients | Application, Domain |
| **Api** | Endpoints, authentication, rate limiting, middleware, hosted services | all of the above |

`Application` owns the interfaces; `Infrastructure` implements them. Swapping Ollama for Azure
OpenAI, or local disk for Blob Storage, is a registration change — there is no `if (provider ==
...)` in any business rule.

## Minimal APIs, not controllers

Endpoints are static methods grouped by feature:

```csharp
var group = routes.MapGroup("/api/documents").WithTags("Documents");

group.MapPost("/", UploadAsync)
     .RequireRateLimiting(RateLimiting.Ai);      // parsing and embedding really is model work

group.MapGet("/", ListAsync)
     .RequireRateLimiting(RateLimiting.Api);     // one indexed SELECT
```

Controllers would add a class and a base class to gain attribute routing that is not needed. The
grouping is explicit, the dependencies are parameters, and the whole surface of an endpoint is one
method.

:::note A bug this shape caused, and cured
Every document route once shared the `Ai` limiter. That policy is a **concurrency** limiter of two
with a queue of four, sized for model calls taking tens of seconds — so listing documents, one
indexed `SELECT`, queued behind whatever the model was doing and returned 429. The symptom looked
like the UI hammering the API.

The fix is visible above: the rate limit now sits on the route it describes, not on the group.
:::

## Errors

`Result<T>` for expected outcomes, exceptions for faults.

```csharp
public sealed record Error(string Code, string Message, ErrorKind Kind)
{
    public static Error NotFound(string code, string message) => new(code, message, ErrorKind.NotFound);
    public static Error Forbidden(string code, string message) => new(code, message, ErrorKind.Forbidden);
    // …
}
```

At the edge an `Error` becomes RFC 7807 ProblemDetails with a stable machine-readable `code` and a
correlation id. The frontend keys behaviour off `code`, never off message text.

The distinction that matters to users: a **refusal** is not a **failure**. `knowledge.read_denied`
and a timeout both used to render in the same red panel, so "you may not query the knowledge base"
read as "the system could not check". They call for opposite reactions — a fault invites a retry,
a refusal will be refused again.

## Configuration

Strongly typed options with validation on start:

```csharp
services.AddOptions<WorkbenchIdentityOptions>()
    .Bind(configuration.GetSection(WorkbenchIdentityOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
```

A misconfigured deployment fails to start, loudly, rather than coming up and failing per request.
The clearest example: `Identity:Mode = LocalDevelopment` outside the Development environment
**throws at startup**, because a deployment quietly accepting locally-signed tokens is the worst
possible failure mode.

Secrets never live in `appsettings.json`. Locally they come from `.env`, which is git-ignored; in a
deployment they come from environment variables or Key Vault. Nothing logs an API key, a password,
or a full `Authorization` header.

## Background work

Two hosted services, and both exist because of something that actually went wrong.

**`BackgroundWorkflowRunner`** executes workflow runs off the request thread. A multi-agent run
takes minutes — far longer than any sensible HTTP timeout — so starting one returns `202 Accepted`
with an id and the work continues whether or not the browser stays open.

**`StaleWorkflowReconciler`** closes out runs their process abandoned. If the API stops mid-run, the
row stays `Running` forever, because the only thing that would have written a final status went
away with it. Five such rows sat there for two days before the run list made them visible.

Its bound is the whole design:

```csharp
var timeout = TimeSpan.FromSeconds(_options.CurrentValue.TimeoutSeconds) + Grace;
var cutoff = DateTimeOffset.UtcNow - timeout;
```

Failing every in-flight row at startup is correct for one instance and destructive for two:
instance B would fail instance A's live runs every time it booted. No legitimate run outlives its
own timeout, whoever owns it — so the timeout is safe to judge by without knowing who else is
running. `WaitingForApproval` is excluded, because that run is waiting for a person.

## Rate limiting

Three policies, because three kinds of work cost differently:

| Policy | Shape | For |
|---|---|---|
| `Api` | 120 requests / 60s, sliding | Ordinary reads |
| `Ai` | **Concurrency** 2, queue 4 | Model calls — the scarce resource is the model, not the request rate |
| `Workflows` | Token bucket, burst 5 | Starting runs. Polling an existing run does not draw on it |

Partitioned per tenant. There is also a per-tenant daily **token** quota in PostgreSQL rather than a
cache, because a quota that resets when a cache evicts is one you get around by waiting.

## Observability

Structured logging with Serilog, correlation ids on every request, OpenTelemetry traces. The
correlation id is returned in every response and shown in the UI, so "it did something odd" becomes
a single query.

Health checks are split: `/health` for liveness, `/health/ready` for dependencies. Readiness only
checks what this deployment actually uses — registering a Qdrant check unconditionally once made
`/health` throw under the Azure profile.
