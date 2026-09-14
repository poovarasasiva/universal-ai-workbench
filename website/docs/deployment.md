---
id: deployment
title: Deployment
sidebar_position: 17
---

# Deployment

## The honest starting point

This application currently has **no deployed environment**. What exists is the part that must be
right first: a production `Dockerfile` running as a non-root user with a liveness healthcheck,
built and smoke-tested on every CI run, and a configuration model with no secrets in source.

What follows is the decision, not a description of something already running.

## The constraint nobody mentions

The requirement is that deployment stays free. For the frontend and the API that is achievable. For
**the model it is not**, and that is the first thing to settle.

Ollama needs gigabytes of RAM with a model loaded — 1.7 GB for a 1.5B model on this machine. No free
tier will host that. So a deployed instance must call a hosted model, and the realistic free options
are a provider's free tier rather than Azure OpenAI, which bills per token.

That is a genuine fork in the road:

| Choice | Consequence |
|---|---|
| Hosted model free tier (Groq, Google AI Studio, OpenRouter) | Free, rate-limited, and the model differs from local |
| Azure OpenAI | Costs money, and is the profile the code already supports |
| Deploy without chat | Free and pointless |

The application is already provider-agnostic through `IChatClient`, so this is configuration — but
it is a decision to make deliberately, not one to discover after choosing a host.

## Hosting the API

The shape of the decision matters more than today's exact free-tier numbers, which change. Verify
current limits before committing.

| Option | Cold start | Notes |
|---|---|---|
| **Render free** | Slow — spins down after inactivity, tens of seconds to wake | Simplest possible setup, native Docker, good CI integration. The cold start is the complaint |
| **Google Cloud Run** | Fast — seconds, scale-to-zero | Container-native, generous free request allowance, straightforward from a `Dockerfile`. The strongest replacement for Render |
| **Azure Container Apps** | Fast, scale-to-zero | Free monthly vCPU/memory grant. Natural fit if the rest goes Azure, and keeps the Azure profile coherent |
| **Fly.io** | Fast — machines suspend and resume | Allowances have tightened; check what is currently free |
| **Oracle Cloud Always Free** | **None** — an always-on VM | Genuinely eliminates cold start, and genuinely adds server administration |

### Recommendation

**Move the API to Google Cloud Run or Azure Container Apps.** Both take the existing `Dockerfile`
unchanged, both scale to zero so they stay free, and both wake in seconds rather than tens of
seconds — which is the actual complaint about Render.

Prefer **Azure Container Apps** if the deployment is going to use Azure OpenAI and Blob Storage
anyway, since one provider means one identity model and one bill.

**Keep Render** if simplicity outweighs the cold start. It is not wrong — it is slow to wake, and
that is a real but narrow problem.

**Do not** take the Oracle VM unless you want to run a server. An always-on VM removes the cold
start and hands back patching, monitoring and a machine to secure.

## Hosting the frontend

Netlify is the right answer and worth keeping. Static output, atomic deploys, instant rollback,
free for this size. The one thing to get right is a rewrite so deep links work:

```toml
# netlify.toml
[[redirects]]
  from = "/*"
  to = "/index.html"
  status = 200
```

Without it, refreshing on `/workflows/abc` returns 404 — the router never gets a chance.

:::tip This is where stale chunks bite
Every screen is a lazy chunk with a content hash. After a deploy, a browser holding the previous
`index.html` asks for chunk filenames that no longer exist and fails with "Failed to fetch
dynamically imported module".

The application already handles this: a failed lazy navigation triggers one reload straight to the
destination, recorded per tab so a genuinely broken build surfaces instead of looping. A retry
cannot work — it requests the same dead URL.
:::

## Data

Free managed tiers exist for everything this needs:

| Store | Free option |
|---|---|
| PostgreSQL | Neon, Supabase |
| Qdrant | Qdrant Cloud free cluster |
| MongoDB | Atlas M0 |
| Redis | Upstash |

Nothing in the application assumes a local database. Connection strings come from configuration and
arrive as environment variables. A managed PostgreSQL needs the connection string and
`SSL Mode=Require`, which most providers enforce anyway.

`docker-compose.yml` exists to make the *local* case one command — it is not the deployment model.

## Configuration and secrets

Environment variables, using the double-underscore convention that maps onto configuration sections:

```bash
ConnectionStrings__Postgres=Host=...;Database=...;SSL Mode=Require
Identity__Mode=JwtBearer
Identity__Authority=https://login.microsoftonline.com/<tenant>/v2.0
Identity__Audience=api://<application-id>
AI__Provider=AzureOpenAI
```

Two rules, both enforced rather than documented:

**`Identity:Mode=LocalDevelopment` outside Development throws at startup.** A deployment accepting
locally-signed tokens is the worst failure available, so it cannot start.

**Options are validated on start.** A missing or malformed setting fails immediately and loudly,
not on the first request that needs it.

## Before a first deployment

1. Decide the model provider — the fork at the top of this page.
2. Replace the development token issuer with a real one. See
   [Authentication](./authentication.md), including the `sessionStorage`/XSS caveat.
3. Provision the managed data stores and set connection strings.
4. Add a deploy job to the existing workflow, after tests and the container smoke test.
5. Run the migrations as an explicit step rather than at startup.
6. Confirm `/health/ready` reports every dependency the deployment actually uses — a check
   registered unconditionally once made `/health` throw under the Azure profile.
