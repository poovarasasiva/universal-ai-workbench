# CI

Five jobs, arranged so the cheapest thing that can fail fails first.

| Job | Needs | Runs in | Gates on |
|---|---|---|---|
| `build-and-test` | — | ~1 min | Build with warnings-as-errors, 113 unit tests, dataset hygiene |
| `capability-contracts` | build | ~2 min | 7 contract evals against a real API + PostgreSQL |
| `frontend` | — | ~1 min | Production Angular build |
| `dependencies` | — | ~1 min | Vulnerable NuGet and npm packages |
| `container` | build | ~2 min | Image builds and reports liveness |

## What runs, and what deliberately does not

**Runs on every push.** Unit tests, dataset hygiene, capability contracts, frontend build, dependency audit, container smoke test. Together under five minutes.

**Does not run.** Pipeline evaluations, which make one model call per case. Three datasets take about five minutes locally against a small model on CPU; in CI they would need a multi-gigabyte model download before the first assertion, and their result is a quality threshold rather than a pass/fail fact. Run them deliberately, before a release or after changing a prompt, a model or retrieval:

```bash
RUN_PIPELINE_EVALS=1 dotnet test tests/UniversalAIWorkbench.AIEvaluationTests
```

## Why capability contracts can run in CI at all

Because they call **no model**. They exercise tool correctness — does `search_incidents` with `withinDays: 1` actually find yesterday's incident — which is a property of the tool rather than of the model.

That is why the availability check probes `/health/live` rather than `/health/ready`. Readiness gates on the model runtime; gating a model-free suite on a model would force a gigabyte download for a dependency it never touches.

The job needs only PostgreSQL. Redis is left unset so the API falls back to an in-memory cache, and `Features__Rag=false` keeps readiness from waiting on a Qdrant that is not running.

## Dependency policy

- **High or critical** advisory in a NuGet package, direct or transitive → build fails. A vulnerability two levels down is still in the deployed binary.
- **Moderate or low** → warning in the log, build passes.
- **Deprecated** packages are listed, never fatal. `xunit` 2.x currently reports as Legacy in favour of v3; that is information for a future upgrade, not a reason to block a merge.
- **npm** fails at high or above.

Current state: no vulnerable packages in either ecosystem.

## The container job

The image is built on every run, so a Dockerfile that has drifted from the solution fails here rather than during a release.

The smoke test starts it in **Production** with a deliberately unreachable database, and asserts the posture rather than merely that it starts:

| Check | Expected | Why |
|---|---|---|
| `/health/live` | 200 | Liveness must not touch a dependency, or an orchestrator restarts the container over a database blip |
| `/health/ready` | 503 | Readiness must fail when a critical dependency is down |
| `/api/dev/token` | not 200 | The local token issuer must not exist outside Development |
| `/api/capabilities` unauthenticated | 401 | Authorization defaults to closed |
| API docs | not 200 | Development only |
| Process user | `app`, uid 1654 | A container escape lands unprivileged |

One observed detail worth knowing: unmatched routes return **401 rather than 404**, because the fallback authorization policy runs before routing resolves nothing. That is a mild improvement rather than a problem — an unauthenticated caller cannot enumerate which routes exist.

## What is not here yet

- No deployment stage. Building an image is not shipping one, and there is no target to ship to.
- No SAST beyond compiler warnings-as-errors.
- No SBOM.
- Migrations are applied at startup in Development only. A production deploy must apply them as a separate step, or a rolling deployment can have two versions racing to alter one schema.


## Static analysis, and where its findings live

CodeQL runs over C# and TypeScript with the `security-and-quality` suite. Its results are **not** in
the GitHub Security tab, and that is a constraint rather than a choice.

Publishing there needs GitHub Advanced Security, which is free on public repositories and a paid
product on private ones. This repository is private, so the upload is refused — and it is refused
*after* the analysis has finished, which is a confusing failure to read: the job log shows CodeQL
building its database, evaluating every query, interpreting results, and only then:

```
Code scanning is not enabled for this repository.
```

Nothing had gone wrong with the analysis. It had nowhere to put the answer.

So the findings are gated in the build instead, by `scripts/ci/gate-sarif.py`, and the raw SARIF is
kept as a build artifact for thirty days. The gate fails on `security-severity >= 7.0` — high and
critical — and counts everything else without failing. That threshold matches the dependency
audit's, and for the same reason: the `security-and-quality` suite reports maintainability
observations alongside vulnerabilities, and a job that failed on every one of those would be
switched off within a week.

If this repository is ever made public, the better arrangement is the original one: restore
`security-events: write`, set `upload: true`, and delete the gate step. The Security tab deduplicates
findings across runs, tracks them as they are fixed, and does not need anyone to download an
artifact.


### Findings the gate reports but does not fail on

Three rules account for most of what CodeQL reports here, and each is worth knowing about before
someone tries to drive the count to zero.

**`cs/log-forging` on the idempotency key.** The key is validated against an allow-list of
characters before it reaches a log line, so by the time it is logged it cannot contain a newline or
a terminal escape. CodeQL still reports it: the validation is a guard that returns 400, not a
transformation of the value, and its dataflow analysis does not model `key.All(predicate)` as a
sanitiser. The finding is correct about the shape of the code and wrong about the risk.

**`cs/path-combine` in `LocalFileStorage`.** Three sites. One combines a base directory with a
literal; one combines two already-sanitised segments; one is inside `ResolveWithinRoot`, which now
rejects a rooted path before combining and verifies containment afterwards. All three are safe and
all three are still reported, because the guard is a preceding `if` rather than something the
analysis can follow.

**`cs/local-not-disposed` in tests.** `MemoryStream` fixtures, which need no disposal.

None of these are contorted to satisfy the tool. A guard that a static analyser cannot follow is
still a guard, and rewriting working code so a tool can prove what a reader can already see is how
a codebase acquires indirection nobody can justify later. What *was* worth changing is recorded in
the commit that made these changes: an input that genuinely was not validated, a precondition that
was implicit, and a stream whose correctness depended on an absent statement.
