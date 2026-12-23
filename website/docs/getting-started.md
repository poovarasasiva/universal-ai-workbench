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

## Before you start

| | Requirement | Notes |
|---|---|---|
| 🧠 | **RAM — 8 GB minimum**, 16 GB comfortable | The real constraint. See below |
| 💾 | **Disk — ~10 GB** | Model weights are most of it |
| 🐳 | **Docker Desktop** | Required — runs every dependency |
| 🔷 | **.NET 10 SDK** | The API and four class libraries |
| 🟩 | **Node 20+** | The Angular frontend |
| 🔑 | **AI credentials** | **Not required.** Models run locally on Ollama |

:::warning Resource note — memory is the real constraint
Ollama holds about **1.7 GB** with a model loaded; the other containers add ~700 MB. On an 8 GB
machine also running a browser and an IDE, you are close to the edge.

When memory runs out, the symptoms **do not say "out of memory"**: lazy chunks fail with `Failed to
fetch dynamically imported module`, containers get killed, and test workers time out as `Failed to
start forks worker` — which reads as a broken test suite.

**Check free memory before debugging the application.**
:::

## 1️⃣ Run

```powershell
./scripts/start.ps1
```

Containers, API and frontend, in that order — each waited on until it actually answers. First run
also pulls the model. Afterwards use `-SkipModelPull`.

<details>
<summary><strong>Prefer to run the three parts yourself?</strong></summary>

```bash
docker compose up -d                                    # 1. infrastructure
dotnet run --project src/UniversalAIWorkbench.Api       # 2. API (migrates + seeds on first run)
cd frontend && npm install && npm start                 # 3. frontend, another terminal
```

</details>

Using Visual Studio, VS Code, or online services instead of Docker? The
[configuration and run guide](pathname:///configuration-guide.html) covers each, and builds the settings for you.

## 2️⃣ Verify

| | URL |
|---|---|
| 🖥️ Application | `http://localhost:4200` |
| 📋 Local runbook | `http://localhost:4200/runbook.html` |
| 🔌 API reference | `http://localhost:5080/scalar/v1` |
| ❤️ Readiness | `http://localhost:5080/health/ready` |

<div class="cards">
<div class="card-tile"><div class="tile-title">📋 Need help running locally?</div><p>The <b>Local Runbook</b> shows live status for every service, gives each a start and stop button, and lists every command with a copy button. Open it with <code>./scripts/runbook.ps1</code>.</p></div>
</div>

## 3️⃣ Sign in

Tenant `acme`, user `alice`, role **Admin**. The roles are real — signing in as `Viewer` genuinely
removes access rather than hiding buttons.

![Choosing an account on the sign-in screen](/img/screens/sign-in.png)

## 4️⃣ Five things worth trying

Each one shows a part of the platform that is actually interesting.

### 1️⃣ Ask about business data

**Do:** in Chat, ask *"What is the status of order ORD-1001?"*
**Expect:** a correct answer, and a capability trail showing `get_order_status` ran.
**If it fails:** the model is still loading — see the cold-start note below.

### 2️⃣ Prove the filtering is real

**Do:** ask *"list the orders which are not yet delivered"*
**Expect:** exactly ORD-1002 and ORD-1003. The filter ran in SQL, not in the model's head.
**If it fails:** check the trail shows `search_orders`, not `get_customer_orders`.

### 3️⃣ See tenant isolation

**Do:** run a knowledge search as `acme`, sign out, repeat as `contoso`.
**Expect:** neither tenant sees the other's documents.
**If it fails:** that is a genuine bug — capture the correlation id.

### 4️⃣ Hit a permission boundary

**Do:** start "Cancel an order" as **Analyst**, then again as **Admin**.
**Expect:** Analyst is refused — the role may *request* a high-risk action, not execute one. Admin's
run **pauses** in Approvals showing the exact arguments.
**If it fails:** confirm the role you signed in with.

### 5️⃣ Turn a capability off

**Do:** disable one in Capabilities, then use it in Chat.
**Expect:** refused — **including for the Admin who just turned it off**. Off means off.
**If it fails:** check the capability name matches the one you disabled.

## What is normal

| Observation | |
|---|---|
| **The first answer takes a while** | ✅ **Cold starts are expected** while the model loads into memory for the first time. Subsequent answers are much faster |
| `/health/ready` returns 503 at startup | ✅ Dependencies are still coming up. That is what readiness is *for* |
| The model is not a great conversationalist | ✅ A small model is chosen to fit a laptop and follow tool schemas reliably |
| Containers disappear | ❌ Out of memory — see the resource note above |

<details>
<summary><strong>The actual numbers, if you want them</strong></summary>

On a CPU-only machine: roughly **200 seconds** for the first answer after a restart while the model
loads, then around **40 seconds** warm. `AI:TimeoutSeconds` is 300 in Development for exactly this
reason.

This is hardware, not the platform — a GPU or a hosted model changes it entirely.

</details>

## Quick fixes

| Problem | Fix |
|---|---|
| `/health/ready` 503 | `docker compose ps` — Ollama takes longest |
| First chat times out | Model still loading: `docker logs -f universal-ai-workbench-ollama-1` |
| "Too many requests" | You are sharing the AI concurrency budget with a running chat |
| Build fails with MSB3021 | The running API holds its own DLLs. `./scripts/restart-api.ps1` |
| A change does not appear | The dev server rebuilt under the tab. Reload once |
| Containers vanish | Out of memory |

→ [Full troubleshooting](./troubleshooting.md)
