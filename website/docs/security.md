---
id: security
title: Security
sidebar_position: 14
---

# Security

Two threat models apply at once: the ordinary web application one, and the agentic one, where part
of the system takes instructions from text it was given.

## The agentic threats

### Prompt injection

A document, a web page or a user message contains instructions aimed at the model.

The defence is not a cleverer prompt. It is that **the model has no authority**. It can name a
capability and supply arguments; it cannot grant itself a permission, disable a policy, or skip an
approval. A successful injection gets the model to *ask* for something — and the same three gates
refuse it that would refuse a user asking directly.

On top of that:

- Untrusted text is **fenced as data** before it enters a prompt.
- Input guardrails check for injection patterns before any model call.
- Output guardrails stop leaked tool-call syntax reaching a user.

### Excessive agency

The classic agentic failure: the model can do more than the task needs.

- Tools are bound **per request** to one authenticated caller. A Viewer's model never sees a
  capability a Viewer may not use.
- `ExposeViaMcp` is opt-in, so an external MCP client gets a smaller surface than a signed-in user.
  `cancel_order` is not exposed at all.
- High-risk capabilities cannot execute without a human decision.

### Runaway loops

Bounded on several axes: `MaxSteps`, `MaxToolCalls`, `MaxAgentTurns`, `MaxParallelOperations`, a
run timeout, plus a per-tenant daily token quota. A loop costs a bounded amount and then stops.

### SSRF, in three layers

`fetch_page` is the one capability that reaches the internet, and one check is not enough:

1. **URL shape** — scheme must be http/https, no credentials, no unusual ports.
2. **Host allow-list** — configured, and empty by default.
3. **Connect-time address check** — the resolved IP is checked against private ranges at the moment
   of connection.

The third layer exists because the first two can be defeated by DNS rebinding: a hostname that
resolves to a public address when checked and a private one when connected. This was verified
against a real socket, not reasoned about.

## The ordinary threats

| OWASP concern | Where it is handled |
|---|---|
| Broken access control | Three gates, fallback-deny policy, tenant query filters. See [Authorization](./authorization.md) |
| Cryptographic failures | No secret in source or `appsettings.json`; `.env` is git-ignored |
| Injection | EF Core parameterises everything; capability arguments are schema-validated |
| Insecure design | Approval gates, append-only audit, fail-closed policy |
| Security misconfiguration | Options validated on start; `LocalDevelopment` refused outside Development |
| Vulnerable components | Dependency audit in CI over NuGet and npm, transitive included |
| Identification and authentication | See [Authentication](./authentication.md) |
| Software and data integrity | CycloneDX SBOM for both stacks, published per build |
| Logging and monitoring | Correlation ids, structured logs, append-only audit of allowed **and refused** calls |
| SSRF | Three layers, above |

### XSS

Angular escapes interpolated content by default. There is **one** `bypassSecurityTrust*` call left
in the codebase — and it was removed from the icon component when that moved to building SVG with
`createElementNS` instead of parsing an HTML string. A component that takes a string and trusts it
is exactly the thing that later gets handed a value from an API "just this once".

### Tenant isolation

Enforced by EF Core global query filters rather than by remembering a `WHERE` clause. Crossing
tenants requires an explicit `AssignSystemContext()`, so it is a visible act.

### Audit immutability

A PostgreSQL trigger rejects `UPDATE` and `DELETE` on the audit table. Verified by attempting a
delete as the table owner — it was refused.

## Static analysis

CodeQL runs over C# and TypeScript on every push, with the `security-and-quality` suite. Findings
are **gated in the build** rather than only published, because a private repository cannot publish
to the Security tab without GitHub Advanced Security, and a scan nobody reads is a checkbox.

High and critical fail the build; the rest are counted and reported.

Three findings it caught, and what they taught:

**`cs/log-forging`** — a caller-supplied idempotency key was length-checked but not
character-checked, so a newline could forge log lines. Now validated against a character set.

**`cs/path-combine`** — `Path.Combine` silently discards everything before a rooted segment.

**`cs/local-not-disposed`** — and this one is why findings need judgement rather than obedience.
The obvious fix would have been a bug: disposing that `StreamReader` would have closed the
underlying request stream. It takes `leaveOpen: true` instead.

## What is deliberately not done

- **No CSRF tokens.** The API is stateless with bearer tokens and no cookie auth, so there is
  nothing for a cross-site request to ride on. Adding tokens would be ceremony.
- **No rate limiting by IP.** Limits are per tenant, which is the unit that actually consumes the
  model.
- **No secret scanning beyond CI.** Local `.env` is git-ignored and never logged.
