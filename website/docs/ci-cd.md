---
id: ci-cd
title: CI/CD
sidebar_position: 18
---

# 🔁 CI/CD

<div class="in-one-line">
One GitHub Actions workflow, <strong>seven jobs</strong>, on every push. Each one exists to catch a
different kind of wrong.
</div>

## The pipeline

```mermaid
flowchart TD
    D["👩‍💻 Developer"] --> P["git push"]
    P --> B["🔨 Build<br/><small>warnings as errors</small>"]
    B --> UT["🧪 Unit tests<br/><small>596 backend · 193 frontend</small>"]
    UT --> EV["🤖 Capability evals<br/><small>full stack, real model</small>"]
    EV --> SEC["🔐 Dependency audit<br/>+ CodeQL"]
    SEC --> IMG["🐳 Container build<br/><small>posture asserted</small>"]
    IMG --> SB["📋 SBOM"]
    SB --> OK["✅ Green"]
```

| Job | What it does |
|---|---|
| 🔨 **Build and unit tests** | `dotnet build` with warnings as errors, then 596 tests |
| 🤖 **Capability contract evals** | Starts the full stack in containers, runs evals against a real model |
| 🖥️ **Frontend build and tests** | Production build, then 193 tests |
| 🔐 **Dependency audit** | NuGet and npm, transitive included, fails on high or critical |
| 🐳 **Container** | Builds the production image and asserts its **posture**, not merely that it starts |
| 📋 **SBOM** | CycloneDX over both stacks, fails if a generator returns nothing |
| 🔍 **Static analysis** | CodeQL over C# and TypeScript, **gated in the build** |

## Four things learned the hard way

<details>
<summary><strong>1. A green tick can be a broken step</strong></summary>

The SBOM job checks the **component count**, not the exit code:

```bash
if [ "$backend" -lt 1 ] || [ "$frontend" -lt 1 ]; then
  echo "::error::An SBOM came back empty; the generator did not see the project."
  exit 1
fi
```

A generator that runs, finds nothing, and exits zero produces an empty SBOM and a passing job.
**That is worse than a failure, because it looks like evidence.**

</details>

<details>
<summary><strong>2. CodeQL "failing" was a missing paid feature</strong></summary>

The first run went red on both analysis jobs and the log read like CodeQL had failed. It had not:
publishing to the Security tab needs **GitHub Advanced Security**, free on public repositories and
paid on private ones.

Findings are now **gated in the build** with a script, and the SARIF kept as an artefact. Better
anyway — a finding that only appears on a tab nobody opens is not a gate.

</details>

<details>
<summary><strong>3. A flag remembered in three places is forgotten in the fourth</strong></summary>

`npm ci` passed while `npm sbom` failed, because a peer-dependency exception had been put on one
command rather than declared once. It now lives in `frontend/.npmrc` with its reasons.

The underlying exception: `@angular/build` declares `peerOptional vitest ^4.0.8` and the suite runs
on vitest 5. 4.0.8 cannot start its forks runner on the development machine and 4.1.11 crashes
npm's own peer resolver — both re-tested after ruling out memory pressure. Nothing at runtime
depends on the declared range.

</details>

<details>
<summary><strong>4. Run the whole workflow locally first</strong></summary>

Every job was run locally, job by job, before it ever ran on a runner. The alternative is
discovering YAML mistakes one push at a time.

The gate script is a **file**, not an inline heredoc — embedding Python in YAML produced escaping
bugs that only showed up on the runner.

</details>

## 📚 Documentation deployment

This site is deployed by **Netlify**, building from `website/` on every push to `master`.

<details>
<summary><strong>Why not GitHub Pages</strong></summary>

It was the first choice and turned out not to be available: a Pages site needs a **public**
repository on the Free plan, and this repository is private by choice.

The build passed and only the publish step failed, with a bare `HttpError: Not Found` that read
like a broken workflow rather than a setting nobody had turned on. Netlify supports private
repositories on its free tier and already hosts the application — one fewer platform to think
about.

</details>

### Setting it up

Everything is in `website/netlify.toml` except one field, because Netlify must be told where to
look before it can read a config file there:

1. **Add new site → Import from Git**, pick this repository
2. Set **Base directory** to `website`
3. Leave build command and publish directory blank — `netlify.toml` supplies them

The config pins Node 22, treats hashed assets as immutable and HTML as never-cacheable, and
deliberately adds **no SPA rewrite**: Docusaurus emits real directories, so a catch-all would serve
`index.html` for a genuinely missing page instead of the 404 the site already builds.

### Why CI still builds it

Netlify builds on its own schedule, and its failures appear in its own dashboard. Building here too
means a broken link fails **next to the commit that caused it**.

`onBrokenLinks` is `throw` — documentation that links to a renamed page is worse than documentation
that is missing, because a reader trusts it until it wastes their time.

→ [Deployment](./deployment.md)
