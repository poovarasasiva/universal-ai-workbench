---
id: getting-started
title: Running it locally
sidebar_label: Running it locally
sidebar_position: 2
---

# 🚀 Running it locally

<div class="in-one-line">
Everything runs on your machine and costs <strong>nothing</strong>. No API key, no cloud account.
One command.
</div>

## 1. Prerequisites

| | Need | Why |
|---|---|---|
| 🔷 | **.NET 10 SDK** | The API and four class libraries |
| 🟩 | **Node 20+** | The Angular frontend |
| 🐳 | **Docker Desktop** | PostgreSQL, Qdrant, Redis, Ollama |
| 🧠 | **~8 GB RAM** | Read the warning below — this matters more than it looks |

:::warning Memory is the real constraint
Ollama holds about **1.7 GB** with a model loaded; the other containers add ~700 MB. On an 8 GB
machine also running a browser and an IDE, you are close to the edge.

When memory runs out the symptoms **do not say "out of memory"**: Chrome discards a tab and lazy
chunks fail with `Failed to fetch dynamically imported module`, containers get killed, and test
workers time out as `Failed to start forks worker` — which reads as a broken test suite.

**Check free memory before debugging the application.**
:::

## 2. Run

```powershell
./scripts/start.ps1
```

Containers, API and frontend, in that order, each waited on until it actually answers. First run
also pulls the model — several GB, once. Afterwards use `-SkipModelPull`.

<details>
<summary><strong>Prefer to run the three parts yourself?</strong></summary>

```bash
docker compose up -d                                    # 1. infrastructure
dotnet run --project src/UniversalAIWorkbench.Api       # 2. API (migrates + seeds on first run)
cd frontend && npm install && npm start                 # 3. frontend, another terminal
```

</details>

## 3. Verify

| | URL |
|---|---|
| 🖥️ Application | `http://localhost:4200` |
| 📋 **Runbook** — live status, start/stop buttons | `http://localhost:4200/runbook.html` |
| 🔌 API reference | `http://localhost:5080/scalar/v1` |
| ❤️ Readiness (names each dependency) | `http://localhost:5080/health/ready` |

```powershell
./scripts/runbook.ps1        # opens the runbook with working controls
./scripts/demo.ps1 -Demo All # exercises the whole stack from the terminal
```

Sign in with tenant `acme`, user `alice`, role **Admin**. The roles are real — signing in as
`Viewer` genuinely removes access rather than hiding buttons.

## 4. What is normal, and what is not

| Observation | Normal? |
|---|---|
| First answer takes ~200s | ✅ The model is loading. Warm answers ~40s on CPU |
| `/health/ready` returns 503 at startup | ✅ Ollama is not up yet. That is what readiness is *for* |
| The model is not a good conversationalist | ✅ `qwen2.5:1.5b` is chosen to fit a laptop and follow tool schemas |
| Containers disappear | ❌ Out of memory |

## 5. Five things worth trying

These are the parts that are actually interesting.

1. **Ask "What is the status of order ORD-1001?"** — then expand the capability trail. The answer
   came from a tool call, and the trail proves it.
2. **Ask "list the orders which are not yet delivered"** — you get ORD-1002 and ORD-1003 only. The
   filter ran in SQL, not in the model's head.
3. **Sign in as `acme`, then `contoso`**, same knowledge search. The second tenant sees none of the
   first one's documents.
4. **Start "Cancel an order" as Analyst** → refused: the role may *request* a high-risk action, not
   execute one. **Run it again as Admin** → it pauses in Approvals showing the exact arguments.
5. **Turn a capability off in Capabilities, then use it in Chat** → refused, including for the Admin
   who just turned it off. Off means off.

## Quick fixes

| Problem | Fix |
|---|---|
| `/health/ready` 503 | `docker compose ps` — Ollama takes longest |
| First chat times out | Model still loading: `docker logs -f universal-ai-workbench-ollama-1` |
| "Too many requests" | You are sharing the AI concurrency budget with a running chat |
| Build fails with MSB3021 | The running API holds its own DLLs. `./scripts/restart-api.ps1` |
| Page fails to load after an edit | Dev server rebuilt under the tab. Reload once |
| Containers vanish | Out of memory — see the warning above |

→ [Full troubleshooting](./troubleshooting.md)
