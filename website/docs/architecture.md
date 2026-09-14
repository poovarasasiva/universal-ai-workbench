---
id: architecture
title: Architecture
sidebar_position: 3
---

# Architecture

## The shape

A modular monolith in five projects, with dependencies pointing inward. Nothing in `Domain` knows
that PostgreSQL, Angular or a language model exist.

```text
┌──────────────────────────────────────────────────────────────┐
│  Angular 22 frontend                                          │
│  zoneless · standalone · signals · lazy routes                │
└───────────────────────────┬──────────────────────────────────┘
                            │  JSON over HTTP, bearer token
┌───────────────────────────▼──────────────────────────────────┐
│  UniversalAIWorkbench.Api                                     │
│  minimal APIs · auth · rate limiting · ProblemDetails          │
├───────────────────────────────────────────────────────────────┤
│  .AI                    │  .Infrastructure                     │
│  chat, agents,          │  EF Core, Qdrant, Mongo, Redis,      │
│  workflows, guardrails  │  document storage, HTTP clients      │
├───────────────────────────────────────────────────────────────┤
│  UniversalAIWorkbench.Application                             │
│  capabilities · policy · activity · ports (interfaces)        │
├───────────────────────────────────────────────────────────────┤
│  UniversalAIWorkbench.Domain                                  │
│  entities · Result/Error · permissions · risk levels          │
└───────────────────────────────────────────────────────────────┘
```

`Application` defines interfaces; `Infrastructure` implements them. That is what makes the Azure
profile a configuration change rather than a rewrite — see [Deployment](./deployment.md).

## A request, end to end

Worth following once, because every security decision in the system is on this path.

```text
"Cancel order ORD-1005, the customer changed their mind."
   │
   ├─ 1. Authentication      JWT validated; roles expanded into permission claims
   ├─ 2. Rate limiting       per tenant, by cost - model calls are not metered like reads
   ├─ 3. Input guardrail     prompt-injection and length checks, before any model sees it
   ├─ 4. Model               given only the capability schemas this caller may use
   │                            ↓ asks for cancel_order(orderCode, reason)
   ├─ 5. Permission          does the caller hold order.write?
   ├─ 6. Tenant policy       has this tenant disabled or role-restricted the capability?
   ├─ 7. Risk gate           HighRiskWrite - pause, create an approval, stop
   │                            ↓ a person decides, bound to these exact arguments
   ├─ 8. Execution           ordinary C#. Validated arguments. No model involvement
   ├─ 9. Output guardrail    empty completions and leaked tool syntax never reach a user
   └─ 10. Audit              append-only, enforced by a database trigger
```

Steps 5 to 7 are the reason this project exists. The model proposes; it does not decide.

## Why a modular monolith

An agentic request is a chain of small, latency-sensitive steps sharing one security context. Split
across services, every step in that chain becomes a network hop that has to re-establish who is
asking — which is both slower and more places to get authorization wrong.

The boundaries here are project references, and they are enforced at compile time. If this ever
needs to be several services, those boundaries are where it splits.

## Decisions worth knowing about

### The model never touches anything directly

There is no database connection, no file handle and no HTTP client reachable from a prompt. The
model's only power is to *name* a capability and supply arguments, which are then validated against
a JSON schema before any C# runs.

### Result, not exceptions, for expected failures

"Order not found" and "you may not do that" are outcomes, not exceptions. They return
`Result<T>` and become RFC 7807 ProblemDetails at the edge. Exceptions are reserved for genuine
faults, which keeps stack traces meaningful.

### Tenant isolation is a query filter, not a convention

EF Core global query filters apply the tenant to every query. A developer who forgets a `WHERE`
clause gets isolation anyway. See [Database](./database.md).

### The audit trail is append-only in the database

Not "we only ever insert". A PostgreSQL trigger rejects `UPDATE` and `DELETE`, which was verified
by trying it as the table owner. See [Security](./security.md).

### Activity is streamed, evidence is stored

While a turn runs, a bounded channel streams what is happening to the browser over SSE — and drops
the oldest event if it fills, because a progress display must never block real work. The durable
record is the audit trail, which never drops anything.

## Where to go next

| You want to know… | Read |
|---|---|
| How the Angular app is organised | [Frontend](./frontend.md) |
| How the API is organised | [Backend](./backend.md) |
| How a capability is defined and gated | [Capabilities](./capabilities.md) |
| How an agent decides what to call | [Agents and tools](./agents.md) |
| What stops a prompt from doing damage | [Security](./security.md) |
