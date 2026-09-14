---
id: architecture
title: Architecture
sidebar_position: 3
---

# 🏗️ Architecture

<div class="in-one-line">
<strong>Start simple. Keep boundaries clean. Scale deliberately.</strong><br/>
One deployable application, strict internal boundaries, and dependencies that only ever point
inward.
</div>

<div class="takeaways">
<div class="takeaways-title">Read this if you only have 2 minutes</div>
<ol>
<li><b>It is a modular monolith</b> — one process to run, five projects with enforced boundaries.</li>
<li><b>Dependencies point inward.</b> Domain references nothing, so the rule is checked by the compiler rather than by review.</li>
<li><b>The model never touches data.</b> It names a capability; code decides whether that becomes anything.</li>
<li><b>Every capability call passes three gates</b> — permission, tenant policy, risk — and each can only subtract.</li>
<li><b>Tenant isolation is a query filter</b>, not a <code>WHERE</code> clause somebody has to remember.</li>
</ol>
</div>

## Architecture at a glance

```mermaid
flowchart TD
    U["👤 User"] --> FE["🖥️ Frontend"]
    FE --> API["⚙️ Backend / API"]
    API --> ORCH["✨ AI orchestration"]
    ORCH --> AT["🤖 Agents + 🔧 Tools + 🧠 Models"]
    AT --> DATA["🗄️ Data & external services"]
```

That is the whole request path. Everything below is detail about one of those boxes.

## The one rule

**Dependencies point inward. Always.**

```mermaid
flowchart LR
    API["Api"] --> INF["Infrastructure"]
    API --> AI["AI"]
    INF --> APP["Application"]
    AI --> APP
    APP --> DOM["Domain"]
```

| Project | Responsibility | Knows about |
|---|---|---|
| 🎯 **Domain** | Core entities and business rules | **nothing** |
| 🧩 **Application** | Use cases, capabilities, and the interfaces other layers implement | Domain |
| ✨ **AI** | Model clients, agents, RAG, prompts | Application |
| 🔌 **Infrastructure** | Database, vector store, cache, HTTP clients | Application |
| 🌐 **Api** | HTTP endpoints, auth, middleware, composition | all |

`Domain` references nothing. **That is what makes the rule checkable rather than aspirational** —
the compiler enforces it.

## Why a monolith, not microservices

> **The monolith is deliberate, not accidental.**

| ✅ Why a monolith | ❌ Why not microservices *yet* |
|---|---|
| One deployment, one process | No independent scaling requirement |
| Strong internal boundaries, enforced by the compiler | Operational complexity buys nothing here |
| Easy local development — one command | Network calls and distributed transactions to solve a problem we do not have |
| Lower operational overhead | Eventual consistency where a transaction works today |
| Easier debugging — one stack trace | Boundaries are better maintained in one application, for now |

Because the module boundaries are real, **splitting later is a refactor rather than a rewrite**.
See [ADR-001](https://github.com/poovarasasiva/universal-ai-workbench/blob/master/docs/architecture-decisions/ADR-001-modular-monolith.md).

## Multi-tenancy

```text
🏢 Tenant: acme              🏢 Tenant: contoso
 ├── 👥 Users                 ├── 👥 Users
 ├── 🗄️ Data                  ├── 🗄️ Data
 ├── 📚 Documents             ├── 📚 Documents
 └── 🤖 AI activity           └── 🤖 AI activity
          │                            │
          └────────── ✋ ───────────────┘
              never crosses
```

**The isolation boundary:** tenant comes from a **claim on the validated token** — never a header
or a query parameter — and is applied as a database query filter on every read. A forged header
changes nothing, and a forgotten `WHERE` cannot leak data because no `WHERE` is being relied on.

## Trade-offs

| Decision | Why | Cost accepted |
|---|---|---|
| **Modular monolith** | Simpler deployment and development | Scales as one unit |
| **Local models by default** | Develop and demo with no API cost | Slower and smaller than frontier models |
| **Capabilities, not raw SQL** | Filtering stays deterministic and secure | Every new action needs code |
| **Approval on high-risk actions** | Prevents autonomous execution of sensitive operations | A person is in the path |

## Developer deep dive

<details>
<summary><strong>What happens on one chat request, step by step</strong></summary>

```mermaid
sequenceDiagram
    participant U as 👤 User
    participant API as ⚙️ API
    participant G as 🛡️ Guardrails
    participant M as 🧠 Model
    participant I as 🔒 Capability invoker
    participant DB as 🗄️ PostgreSQL

    U->>API: POST /api/chat  (Bearer token)
    API->>API: Authenticate, expand roles → permissions
    API->>G: Check the input
    G-->>API: ok
    API->>M: Question + the capabilities this caller may use
    M-->>API: "call get_order_status(ORD-1001)"
    API->>I: Invoke by name
    I->>I: Permission? Tenant policy? Risk?
    I->>DB: Parameterised query, tenant filter applied
    DB-->>I: Row
    I-->>M: Result
    M-->>API: Answer in words
    API-->>U: Answer + what was called + correlation id
```

The model never reaches `DB`. It produces a **name and arguments**; the invoker decides whether
that becomes anything.

</details>

<details>
<summary><strong>The three gates, in detail</strong></summary>

| # | Gate | Question | Where | Can it grant? |
|---|---|---|---|---|
| 1 | **Permission** | Does this caller hold it? | Token claims | — |
| 2 | **Tenant policy** | Has an admin disabled or narrowed it? | Database, per tenant | **Never** |
| 3 | **Risk** | Dangerous enough to need a human? | Capability descriptor | — |

Each can only subtract. There is no path that *adds* permission, so no combination of settings can
widen access beyond the role. → [Authorization](./authorization.md)

</details>

<details>
<summary><strong>Where state lives</strong></summary>

| Store | Holds | Why there |
|---|---|---|
| 🐘 **PostgreSQL** | Business data, workflow state, audit | Transactions, and runs must survive a restart |
| 🧮 **Qdrant** | Document embeddings (768-dim) | Vector search is not a relational problem |
| ⚡ **Redis** | Cache, idempotency keys | Cheap to lose, expensive to recompute |
| 🦙 **Ollama** | The models | Local, free, no data leaves the machine |

A workflow's state is in PostgreSQL, not memory. That is why a run survives the API restarting
mid-flight — and why closing the browser does not stop it.

</details>

<details>
<summary><strong>Tenant isolation, in code</strong></summary>

```csharp
modelBuilder.Entity<Order>().HasQueryFilter(o => o.TenantId == _tenant.Current);
```

The filter is on the **model**, so it applies to every query against that entity — including ones
written later by someone who has never read this page.

</details>

## Next

<div class="cards">
<div class="card-tile"><div class="tile-title">🖥️ <a href="/frontend">Frontend</a></div><p>Angular 22 — zoneless, signals, streaming.</p></div>
<div class="card-tile"><div class="tile-title">⚙️ <a href="/backend">Backend</a></div><p>The five projects, in code.</p></div>
<div class="card-tile"><div class="tile-title">✨ <a href="/ai-platform">AI platform</a></div><p>Every AI capability in one map.</p></div>
<div class="card-tile"><div class="tile-title">🗄️ <a href="/database">Database</a></div><p>Schema, filters, migrations.</p></div>
</div>
