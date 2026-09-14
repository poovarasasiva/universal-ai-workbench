---
id: getting-started
title: Running it locally
sidebar_label: Running it locally
sidebar_position: 2
---

# Running it locally

Everything runs on your machine and costs nothing. No API key, no cloud account.

## What you need

| Requirement | Why |
|---|---|
| **.NET 10 SDK** | The API and all four class libraries |
| **Node 20+** | The Angular frontend |
| **Docker Desktop** | PostgreSQL, Qdrant, MongoDB, Redis, Ollama, SearxNG |
| **~8 GB RAM** | See the note below — this matters more than it looks |

:::warning Memory is the real constraint
Ollama holds about **1.7 GB** with a model loaded, and the five other containers add roughly
1 GB more. On an 8 GB machine also running a browser and an IDE you will be close to the edge.

When memory runs out the symptoms are confusing rather than obvious: Chrome discards a tab and its
lazy-loaded chunks fail with `Failed to fetch dynamically imported module`, containers get killed,
and test workers time out reporting "Failed to start forks worker" as though the suite were broken.
If you see any of those, check free memory before debugging the application.
:::

## Start it

```bash
# 1. Infrastructure. First run pulls images and the model - allow several minutes.
docker compose up -d

# 2. The API. Applies migrations and seeds demo data on first start.
dotnet run --project src/UniversalAIWorkbench.Api

# 3. The frontend, in another terminal.
cd frontend
npm install
npm start
```

Then open **http://localhost:4200**.

Sign in with tenant `acme`, user `alice`, role **Admin** to see everything. The roles are real — see
[Authorization](./authorization.md) — so signing in as `Viewer` genuinely removes access rather
than hiding buttons.

## Check it is working

```bash
# The API is up and its dependencies are reachable.
curl http://localhost:5080/health

# One command that exercises the whole stack.
pwsh scripts/demo.ps1 -Demo All
```

## First impressions, and what is normal

**The first answer is slow.** The model loads on the first call after a restart — around 200
seconds on CPU. Afterwards a warm answer takes roughly 40 seconds on a machine without a GPU. That
is hardware, not the platform: `AI:TimeoutSeconds` is set to 300 in Development for exactly this
reason.

**The model is small.** `qwen2.5:1.5b` is chosen to fit a laptop, not to be clever. It follows tool
schemas well, which is what this platform needs from it; it is not a good general conversationalist,
and that is an acceptable trade for running free.

## Things worth trying

These demonstrate the parts that are actually interesting:

1. **Ask "What is the status of order ORD-1001?"** in Chat, then expand the capability trail beneath
   the answer. The answer came from a tool call, not from the model's memory — and the trail proves
   it.
2. **Sign in as `acme`, then again as `contoso`**, and run the same knowledge search. The second
   tenant sees none of the first one's documents. That isolation is enforced by a database query
   filter, not by a `WHERE` clause someone has to remember.
3. **Start the "Cancel an order" workflow as Analyst.** It fails with a clear reason: the role may
   *request* a high-risk action but not execute one.
4. **Run it again as Admin.** Now it pauses, and appears in Approvals showing the exact arguments
   that will run.
5. **Turn a capability off in Capabilities, then use it in Chat.** It is refused — including for the
   Admin who just turned it off. Off means off.

## Common problems

| Symptom | Cause |
|---|---|
| `/health` returns 503 | A container is not up yet. `docker compose ps` — Ollama takes longest |
| First chat times out | The model is still loading. Watch with `docker logs -f universal-ai-workbench-ollama-1` |
| "Too many requests" in Knowledge | You are sharing the AI concurrency budget with a running chat. Document *reads* no longer do this; model calls still queue |
| Frontend builds but pages do not load | The dev server rebuilt under an open tab. Reload once |
| Containers vanish | Out of memory — see the warning above |

More in [Troubleshooting](./troubleshooting.md).
