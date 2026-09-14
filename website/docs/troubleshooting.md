---
id: troubleshooting
title: Troubleshooting
sidebar_position: 20
---

# 🛠️ Troubleshooting

<div class="in-one-line">
Real symptoms, with the causes that actually produced them. <strong>Start with memory</strong> —
it is behind more of these than anything else.
</div>

## 🔴 Start here: check memory

On an 8 GB machine, memory exhaustion causes the most confusing symptoms and **never announces
itself as "out of memory"**.

```powershell
powershell -c "$os=Get-CimInstance Win32_OperatingSystem; '{0:N1} GB free' -f ($os.FreePhysicalMemory/1MB)"
docker stats --no-stream
```

| Symptom | What is really happening |
|---|---|
| `Failed to fetch dynamically imported module` | Chrome discarded the tab's renderer; it lost its module graph |
| A page becomes unresponsive | The renderer is swapping or frozen |
| It works in a new tab | Fresh renderer, fresh memory |
| Containers vanish from `docker ps` | Killed |
| `Failed to start forks worker`, **no tests run** | Vitest could not fork. A full machine reading as a broken suite |
| It happens right after a chat | Model load spikes usage at exactly that moment |

Failed worker starts also leave **orphaned node processes**, which make the next attempt worse.
Check for strays before retrying.

:::tip
`./scripts/verify.ps1` now warns when free memory is under 1.5 GB, because this failure looks like
broken code and is not.
:::

## 🔴 Startup

<details>
<summary><strong><code>/health/ready</code> returns 503</strong></summary>

**Symptom:** readiness fails, liveness is fine.

**Check:** the body now names the failing dependency.

```json
{ "status": "Unhealthy",
  "checks": [{ "name": "qdrant", "status": "Unhealthy",
               "description": "Qdrant is not reachable." }] }
```

**Fix:** `docker compose ps`. Ollama takes longest on a cold start. A 503 *while starting* is
correct behaviour, not a fault.

</details>

<details>
<summary><strong>The API exits during migrations</strong></summary>

**Cause:** PostgreSQL is not reachable — often because the container was killed.

**Fix:** `docker compose up -d`, then check memory.

</details>

<details>
<summary><strong>"Identity:Mode is LocalDevelopment, which is only permitted in Development"</strong></summary>

**This is working as designed.** A deployment quietly accepting locally-signed tokens is the worst
possible failure mode, so it refuses to start instead.

**Fix:** set `ASPNETCORE_ENVIRONMENT=Development`, or configure a real `Authority`.

</details>

<details>
<summary><strong>Build fails with a file lock (MSB3021)</strong></summary>

**Cause:** a running API holds its own DLLs on Windows.

**Fix:** `./scripts/restart-api.ps1` stops it first. The same applies to `npm ci` while the dev
server runs — it deletes `node_modules` and fails with `EPERM` on a native binary.

</details>

## 🔴 Chat

<details>
<summary><strong>The first answer takes minutes</strong></summary>

**Cause:** the model is loading — around 200 seconds on CPU.

**Watch it:** `docker logs -f universal-ai-workbench-ollama-1`

`AI:TimeoutSeconds` is 300 in Development for exactly this reason.

</details>

<details>
<summary><strong>An answer with no capability call</strong></summary>

**Check:** expand the trail beneath the answer. If nothing ran, the answer came from the model's
own recollection rather than your data — **and the UI says so**.

**Treat any specific fact in it as unverified.**

</details>

<details>
<summary><strong>A daily token allowance message</strong></summary>

The per-tenant quota, reset at midnight UTC. It lives in PostgreSQL rather than a cache, because a
quota that resets when a cache evicts is one you get around by waiting.

</details>

## 🔴 Knowledge

<details>
<summary><strong>"Too many requests"</strong></summary>

Model calls share a concurrency budget of **two**. Document *reads* no longer draw on it; asking a
question does.

</details>

<details>
<summary><strong>"Knowledge is not available to your role"</strong></summary>

**Correct behaviour.** `knowledge.read` is not held by Viewer.

This is a permission boundary, not a missing document — a role that may read knowledge would see
the answer. The message says so deliberately.

</details>

<details>
<summary><strong>An upload indexes nothing</strong></summary>

**Cause:** a scanned PDF contains images, not text. Local extraction cannot read it.

The API says so rather than silently indexing an empty document.

</details>

## 🔴 Workflows

<details>
<summary><strong>A run failed with a permission message</strong></summary>

**Usually correct.** Analyst may *request* a high-risk action; only Admin may execute one.

</details>

<details>
<summary><strong>A run shows a dash instead of a duration</strong></summary>

It was **abandoned** — closed by reconciliation after exceeding its timeout, typically because the
API restarted mid-run.

`CompletedAt` records when that was *noticed*, not when the work stopped, so there is no honest
duration to show. A dash is the truthful answer.

</details>

<details>
<summary><strong>A run is stuck at Running</strong></summary>

**Younger than the timeout + 5 minutes:** probably genuinely running.

**Older:** the reconciler will close it on its next pass.

</details>

## 🔴 Frontend

<details>
<summary><strong>A change does not appear</strong></summary>

**Check the dev server output first.** A failed rebuild leaves the *previous* bundle serving, so
the browser shows stale code and looks like a change that did not work.

This is easy to mistake for a bug in the change itself.

</details>

<details>
<summary><strong>Tests report "no tests" and pass nothing</strong></summary>

Memory. See the top of this page.

</details>

## 🔍 The fastest diagnostic: correlation id

Every response carries one, and it is shown in the UI beneath an answer and on every run.

```bash
curl "http://localhost:5080/api/audit/{correlationId}" -H "Authorization: Bearer $TOKEN"
```

That returns **every capability call behind that turn** — allowed and refused — with a reason code
for each refusal. Usually faster than reading logs.
