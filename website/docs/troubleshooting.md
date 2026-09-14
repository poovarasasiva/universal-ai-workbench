---
id: troubleshooting
title: Troubleshooting
sidebar_position: 18
---

# Troubleshooting

Real symptoms, with the causes that actually produced them.

## Check memory first

On a machine with 8 GB, memory exhaustion is the most common cause of the most confusing symptoms —
and it never announces itself as "out of memory".

```bash
# Windows
powershell -c "$os=Get-CimInstance Win32_OperatingSystem; '{0:N1} GB free' -f ($os.FreePhysicalMemory/1MB)"

docker stats --no-stream
```

Ollama holds about **1.7 GB** with a model loaded. The other five containers add roughly 1 GB. A
browser and an IDE take the rest.

### What it looks like when memory runs out

| Symptom | What is really happening |
|---|---|
| `Failed to fetch dynamically imported module` | Chrome discarded the tab's renderer; it lost its module graph |
| A page becomes unresponsive | The renderer is swapping or frozen |
| Works in a new tab | Fresh renderer, fresh memory |
| Containers disappear from `docker ps` | Killed |
| "Failed to start forks worker", no tests run | Vitest could not fork; a full machine reading as a broken suite |
| It happens after a chat | Model load spikes usage at exactly that moment |

Failed test-worker starts also leave **orphaned node processes** behind, which make the next attempt
worse. If tests have been failing this way, check for strays before retrying.

## Startup

**`/health` returns 503.** A container is not ready. `docker compose ps`; Ollama takes longest on a
cold start.

**The API exits during migrations.** PostgreSQL is not reachable — often because the container was
killed. `docker compose up -d` and check the memory.

**"Identity:Mode is LocalDevelopment, which is only permitted in the Development environment."**
Working as designed. Either set `ASPNETCORE_ENVIRONMENT=Development` or configure a real
`Authority`.

**File locks on build.** A running API holds its DLLs:

```bash
taskkill //IM "UniversalAIWorkbench.Api.exe" //F
```

The same applies to `npm ci` while the dev server is running — it deletes `node_modules` and fails
with `EPERM` on a native binary.

## Chat

**The first answer takes minutes.** The model is loading — around 200 seconds on CPU. Watch it:

```bash
docker logs -f universal-ai-workbench-ollama-1
```

**An answer with no capability call.** Expand the trail beneath it. If nothing ran, the answer came
from the model's own recollection rather than your data, and the UI says so. Treat any specific fact
in it as unverified.

**A daily token allowance message.** The per-tenant quota, which resets at midnight UTC. It lives in
PostgreSQL rather than a cache, because a quota that resets when a cache evicts is one you get
around by waiting.

## Knowledge

**"Too many requests."** Model calls share a concurrency budget of two. Document *reads* no longer
draw on it; asking a question does.

**"Knowledge is not available to your role."** Correct behaviour: `knowledge.read` is not held by
Viewer. This is a permission boundary, not a missing document — a role that may read knowledge would
see the answer.

**An upload indexes nothing.** A scanned PDF contains images, not text. Local extraction cannot read
it, and the API says so rather than silently indexing an empty document.

## Workflows

**A run says "Failed" with a permission message.** Usually correct. Analyst may *request* a
high-risk action; only Admin may execute one.

**A run shows a dash instead of a duration.** It was abandoned — closed by reconciliation after
exceeding its timeout, typically because the API restarted mid-run. `CompletedAt` records when that
was noticed, not when the work stopped, so there is no honest duration to show.

**A run is stuck at Running.** If it is younger than the timeout plus five minutes, it is probably
genuinely running. Older than that, the reconciler will close it on its next pass.

## Frontend

**A page fails to load after an edit.** The dev server rebuilt under the open tab. Reload once.

**A rebuild silently did not happen.** Check the dev server output — a failed rebuild leaves the
*previous* bundle serving, so the browser shows stale code and looks like a change that did not
work. This is easy to mistake for a bug in the change.

**Tests report "no tests" and pass nothing.** See the memory section above.

## Getting a correlation id

Every response carries one, and it appears in the UI beneath an answer. With it:

```bash
curl "http://localhost:5080/api/audit/{correlationId}" -H "Authorization: Bearer $TOKEN"
```

That returns every capability call behind that turn — allowed and refused — with the reason code for
each refusal. It is usually faster than reading logs.
