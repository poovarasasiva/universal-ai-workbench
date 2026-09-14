---
id: ci-cd
title: CI/CD
sidebar_position: 16
---

# CI/CD

One GitHub Actions workflow, seven jobs, running on every push.

| Job | What it does |
|---|---|
| **Build and unit tests** | `dotnet build` with warnings as errors, then 296 tests |
| **Capability contract evals** | Starts the full stack in containers and runs evaluations against a real model |
| **Frontend build and tests** | Production build, then 129 tests |
| **Dependency audit** | NuGet and npm, transitive included, fails on high or critical |
| **Container** | Builds the production image and asserts its posture, not merely that it starts |
| **SBOM** | CycloneDX over both stacks, fails if a generator returns nothing |
| **Static analysis** | CodeQL over C# and TypeScript, gated in the build |

## Things learned the hard way

### A green tick can be a broken step

The SBOM job checks the **component count**, not the exit code:

```bash
if [ "$backend" -lt 1 ] || [ "$frontend" -lt 1 ]; then
  echo "::error::An SBOM came back empty; the generator did not see the project."
  exit 1
fi
```

A generator that runs, finds nothing, and exits zero produces an empty SBOM and a passing job. That
is worse than a failure, because it looks like evidence.

### CodeQL "failing" was a missing paid feature

The first run went red on both analysis jobs and the log read like CodeQL had failed. It had not:
publishing to the Security tab needs GitHub Advanced Security, which is free on public repositories
and paid on private ones.

Findings are now **gated in the build** with a script, and the SARIF is kept as an artefact. That
is better anyway — a finding that only appears on a tab nobody opens is not a gate.

### A flag remembered in three places is forgotten in the fourth

`npm ci` passed while `npm sbom` failed, because a peer-dependency exception had been put on one
command rather than declared once. It now lives in `frontend/.npmrc` with its reasons.

The underlying exception: `@angular/build` declares `peerOptional vitest ^4.0.8` and the suite runs
on vitest 5. 4.0.8 cannot start its forks runner on the development machine and 4.1.11 crashes
npm's own peer resolver — both re-tested after ruling out memory pressure. Nothing at runtime
depends on the declared range.

### Run the whole workflow locally first

Every job was run locally, job by job, before it ever ran on a runner. The alternative is
discovering YAML mistakes one push at a time.

The gate script is a **file**, not an inline heredoc. Embedding Python in YAML produced escaping
bugs that only showed up on the runner.

## Deployment

Not wired up yet — there is no target. What exists is the part that has to be right first: a
production `Dockerfile` running as a non-root user with a liveness healthcheck, built and
smoke-tested on every run.

See [Deployment](./deployment.md) for the options and the recommendation.

## Documentation

This site builds from `website/` and publishes to GitHub Pages. Broken links **fail the build**:
documentation that links to a page somebody renamed is worse than documentation that is missing,
because a reader trusts it until it wastes their time.
