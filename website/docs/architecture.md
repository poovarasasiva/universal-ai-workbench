---
id: architecture
title: Architecture
sidebar_position: 3
---

# 🏗️ Architecture

<div class="in-one-line">
A <strong>modular monolith</strong>: one deployable application, strict internal boundaries. One
process to run, and dependencies that only ever point inward.
</div>

## Level 1 — understand it in 30 seconds

```mermaid
flowchart TD
    U["👤 User"] --> FE["🖥️ Frontend"]
    FE --> API["⚙️ Backend / API"]
    API --> ORCH["✨ AI Orchestration"]
    ORCH --> AT["🤖 Agents + 🔧 Tools + 🧠 Models"]
    AT --> DATA["🗄️ Data & External Services"]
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

| Project | Knows about | Contains |
|---|---|---|
| **Domain** | nothing | Entities, enums, rules that are true regardless of technology |
| **Application** | Domain | Capabilities, interfaces, orchestration policy |
| **AI** | Application | Model clients, agents, RAG, prompt handling |
| **Infrastructure** | Application | EF Core, Qdrant, Redis, HTTP clients |
| **Api** | all of the above | Endpoints, auth, middleware, composition |

`Domain` references nothing. That is what makes the rule checkable rather than aspirational — and
it is enforced by the compiler, not by review.

:::tip Why a monolith and not microservices
One team, one database, one deployment. Microservices would add network calls, distributed
transactions and eventual consistency to solve a scaling problem this does not have. The module
boundaries are real, so splitting later is a refactor rather than a rewrite. See
[ADR-001](https://github.com/poovarasasiva/universal-ai-workbench/blob/master/docs/architecture-decisions/ADR-001-modular-monolith.md).
:::

## Level 2 — developer deep dive

<details>
<summary><strong>What happens on one chat request, step by step</strong></summary>

```mermaid
sequenceDiagram
    participant U as 👤 User
    participant API as ⚙️ API
    participant G as 🛡️ Guardrails
    participant M as 🧠 Model
    participant I as 🔒 Capability Invoker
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

The model never reaches `DB`. It produces a *name and arguments*; the invoker decides whether that
becomes anything.

</details>

<details>
<summary><strong>The three gates every capability call passes</strong></summary>

| # | Gate | Question | Where |
|---|---|---|---|
| 1 | **Permission** | Does this caller hold it? | Claims on the token |
| 2 | **Tenant policy** | Has an admin disabled or narrowed it? | Database, per tenant |
| 3 | **Risk** | Is this dangerous enough to need a human? | Capability descriptor |

Each can only subtract. There is no path that adds permission, which means no combination of
settings can widen access beyond the role.

</details>

<details>
<summary><strong>Where state lives</strong></summary>

| Store | Holds | Why there |
|---|---|---|
| **PostgreSQL** | Business data, workflow state, audit | Transactions, and workflow runs must survive a restart |
| **Qdrant** | Document embeddings (768-dim) | Vector search is not a relational problem |
| **Redis** | Cache, idempotency keys | Cheap to lose, expensive to recompute |
| **Ollama** | The models themselves | Local, free, no data leaves the machine |

A workflow's state is in PostgreSQL, not memory. That is why a run survives the API restarting
mid-flight — and why closing the browser does not stop it.

</details>

<details>
<summary><strong>Multi-tenancy</strong></summary>

Tenant comes from a **claim on the validated token**, never a header or a query parameter, so it
cannot be forged by the caller. It is applied as an EF Core global query filter:

```csharp
modelBuilder.Entity<Order>().HasQueryFilter(o => o.TenantId == _tenant.Current);
```

The filter is on the model, so it applies to every query against that entity — including ones
written later by someone who has never read this page. A forgotten `WHERE` cannot leak data
because no `WHERE` is being relied on.

</details>

## Trade-offs taken deliberately

| Choice | Cost | Why anyway |
|---|---|---|
| Modular monolith | Scales as one unit | One team, and the boundaries stay real |
| Local models by default | Slower, smaller than frontier models | Free, private, and provider-portable |
| Capabilities not raw SQL | Every new action needs code | The model cannot invent a query |
| Approval on high-risk | A person is in the path | The action is genuinely dangerous |

## Next

<div class="cards">
<div class="card-tile"><div class="tile-title">🖥️ <a href="/frontend">Frontend</a></div><p>Angular 22, zoneless, signals.</p></div>
<div class="card-tile"><div class="tile-title">⚙️ <a href="/backend">Backend</a></div><p>The layers, in code.</p></div>
<div class="card-tile"><div class="tile-title">✨ <a href="/ai-platform">AI platform</a></div><p>Every AI capability in one map.</p></div>
<div class="card-tile"><div class="tile-title">🗄️ <a href="/database">Database</a></div><p>Schema, filters, migrations.</p></div>
</div>
