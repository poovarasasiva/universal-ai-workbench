---
id: deployment
title: Deployment
sidebar_position: 19
---

# 🚀 Deployment

:::warning The honest starting point
This application has **no deployed environment yet**. What exists is the part that must be right
first: a production `Dockerfile` running as a non-root user with a liveness healthcheck, built and
smoke-tested on every CI run, and a configuration model with no secrets in source.

What follows is **the decision**, not a description of something already running.
:::

## The flow, when it exists

```mermaid
flowchart LR
    C["Code"] --> CI["CI"] --> B["Build"] --> T["Test"]
    T --> IM["🐳 Container"] --> R["Registry"] --> D["Deploy"] --> H["❤️ Health check"]
```

## 🔴 Decide this first: the model

The requirement is that deployment stays free. For the frontend and API that is achievable. **For
the model it is not.**

Ollama needs gigabytes of RAM with a model loaded — 1.7 GB for a 1.5B model here. No free tier
hosts that. A deployed instance must call a hosted model.

| Choice | Consequence |
|---|---|
| **Hosted free tier** (Groq, Google AI Studio, OpenRouter) | Free, rate-limited, and the model differs from local |
| **Azure OpenAI** | Costs money, and is the profile the code already supports |
| **Deploy without chat** | Free and pointless |

The application is provider-agnostic through `IChatClient`, so this is **configuration** — but it is
a decision to make deliberately, not to discover after choosing a host.

## Hosting the API

<details>
<summary><strong>The options, and what actually separates them</strong></summary>

Free-tier numbers change; verify before committing. The *shape* of the decision does not.

| Option | Cold start | Notes |
|---|---|---|
| **Render free** | 🐢 Slow — spins down, tens of seconds to wake | Simplest setup, native Docker. The cold start is the complaint |
| **Google Cloud Run** | ⚡ Seconds, scale-to-zero | Container-native, generous free requests. Strongest Render replacement |
| **Azure Container Apps** | ⚡ Seconds, scale-to-zero | Free monthly vCPU/memory grant. Coherent if the rest goes Azure |
| **Fly.io** | ⚡ Machines suspend and resume | Allowances have tightened — check what is currently free |
| **Oracle Cloud Always Free** | ✅ None — always-on VM | Eliminates cold start, adds server administration |

</details>

### Recommendation

**Google Cloud Run or Azure Container Apps.** Both take the existing `Dockerfile` unchanged, both
scale to zero so they stay free, and both wake in seconds rather than tens of seconds — the actual
complaint about Render.

| If | Then |
|---|---|
| Using Azure OpenAI and Blob Storage anyway | **Azure Container Apps** — one identity model, one bill |
| Simplicity outweighs cold start | **Keep Render.** Not wrong, just slow to wake |
| You want to run a server | Oracle VM — and you now own patching, monitoring and securing it |

## Hosting the frontend

**Netlify.** Static output, atomic deploys, instant rollback, free at this size. One thing must be
right — a rewrite, so deep links work:

```toml
[[redirects]]
  from = "/*"
  to = "/index.html"
  status = 200
```

Without it, refreshing on `/workflows/abc` returns 404 — the router never gets a chance.

:::tip This is where stale chunks bite
Every screen is a lazy chunk with a content hash. After a deploy, a browser holding the previous
`index.html` asks for chunk filenames that no longer exist and fails with *"Failed to fetch
dynamically imported module"*.

The application already handles this: a failed lazy navigation triggers **one** reload straight to
the destination, recorded per tab so a genuinely broken build surfaces instead of looping. A retry
cannot work — it requests the same dead URL.
:::

## Data

| Store | Free managed option |
|---|---|
| PostgreSQL | Neon, Supabase |
| Qdrant | Qdrant Cloud free cluster |
| Redis | Upstash |

Nothing assumes a local database. Connection strings come from configuration.

## Configuration and secrets

Environment variables, double-underscore mapping onto configuration sections:

```bash
ConnectionStrings__Postgres=Host=...;Database=...;SSL Mode=Require
Identity__Mode=JwtBearer
Identity__Authority=https://login.microsoftonline.com/<tenant>/v2.0
Identity__Audience=api://<application-id>
AI__Provider=AzureOpenAI
```

Two rules, **enforced rather than documented**:

1. `Identity:Mode=LocalDevelopment` outside Development **throws at startup**. A deployment
   accepting locally-signed tokens is the worst failure available, so it cannot start.
2. **Options are validated on start.** A missing or malformed setting fails immediately and loudly,
   not on the first request that needs it.

## ✅ Before a first deployment

1. **Decide the model provider** — the fork at the top of this page
2. **Replace the development token issuer** with a real one — see
   [Authentication](./authentication.md), including the `sessionStorage`/XSS caveat
3. **Provision the managed data stores** and set connection strings
4. **Add a deploy job** to the existing workflow, after tests and the container smoke test
5. **Run migrations as an explicit step**, not at startup — a rolling deploy must not have two
   versions racing to alter one schema
6. **Confirm `/health/ready`** reports every dependency this deployment actually uses — a check
   registered unconditionally once made `/health` throw under the Azure profile
