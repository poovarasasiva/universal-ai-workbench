---
id: security
title: Security
sidebar_position: 13
---

# 🔐 Security

<div class="in-one-line">
Two threat models apply at once: the <strong>ordinary web application</strong> one, and the
<strong>agentic</strong> one — where part of the system takes instructions from text it was given.
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>Two threat models apply</b> — the ordinary web one, and the agentic one.</li>
<li><b>Instructions guide; enforcement controls.</b> The model's compliance is never the security boundary.</li>
<li><b>Tenant isolation is enforced in the database</b>, from a token claim.</li>
<li><b>The audit trail cannot be rewritten</b> — the database refuses.</li>
<li><b>Static analysis gates the build</b>, rather than reporting to a tab nobody opens.</li>
</ol>
</div>

## The five areas

<div class="cards">
<div class="card-tile"><div class="tile-title">👤 Identity</div><p>JWT validation, tenant from a claim, tight clock skew.</p></div>
<div class="card-tile"><div class="tile-title">🔑 Authorization</div><p>Three gates. Fallback-deny. Policy can only subtract.</p></div>
<div class="card-tile"><div class="tile-title">🚧 AI security</div><p>Injection, excessive agency, runaway loops, SSRF.</p></div>
<div class="card-tile"><div class="tile-title">🔒 Data</div><p>Tenant query filters, no secrets in source, parameterised queries.</p></div>
<div class="card-tile"><div class="tile-title">📋 Audit</div><p>Append-only by database trigger. Refusals recorded too.</p></div>
</div>

## 🚧 The agentic threats

### Prompt injection

> The defence is not a cleverer prompt. It is that **the model has no authority.**

It can name a capability and supply arguments. It **cannot** grant itself a permission, disable a
policy, or skip an approval. A successful injection gets the model to *ask* for something — and the
same three gates refuse it that would refuse a user asking directly.

On top of that:

1. Untrusted text is **fenced as data** before entering a prompt
2. Input guardrails check injection patterns **before any model call**
3. Output guardrails stop leaked tool-call syntax reaching a user

### Excessive agency

The classic agentic failure — the model can do more than the task needs.

| Control | Effect |
|---|---|
| Tools bound **per request** to one caller | A Viewer's model never sees a capability a Viewer may not use |
| `ExposeViaMcp` opt-in | An external MCP client gets a smaller surface. `cancel_order` is not exposed at all |
| High-risk needs a human | Cannot execute without a named person deciding |

### Runaway loops

Bounded on several axes: `MaxSteps`, `MaxToolCalls`, `MaxAgentTurns`, `MaxParallelOperations`, a
run timeout, **plus a per-tenant daily token quota**. A loop costs a bounded amount and then stops.

### SSRF — three layers

`fetch_page` is the one capability that reaches the internet, and one check is not enough.

```mermaid
flowchart TD
    U["URL from the model"] --> L1["1️⃣ Shape<br/><small>http/https, no credentials, no odd ports</small>"]
    L1 --> L2["2️⃣ Host allow-list<br/><small>configured; empty by default</small>"]
    L2 --> L3["3️⃣ Connect-time address check<br/><small>resolved IP vs private ranges</small>"]
    L3 --> OK["Fetch"]
```

:::note Why the third layer exists
The first two can be defeated by **DNS rebinding**: a hostname that resolves to a public address
when checked and a private one when connected.

**Verified against a real socket**, not reasoned about.
:::

## The ordinary threats

| OWASP concern | Where it is handled |
|---|---|
| Broken access control | Three gates, fallback-deny, tenant query filters → [Authorization](./authorization.md) |
| Cryptographic failures | No secret in source or `appsettings.json`; `.env` git-ignored |
| Injection | EF Core parameterises everything; capability arguments schema-validated |
| Insecure design | Approval gates, append-only audit, fail-closed policy |
| Security misconfiguration | Options validated on start; `LocalDevelopment` refused outside Development |
| Vulnerable components | Dependency audit in CI, transitive included |
| Identification and authentication | → [Authentication](./authentication.md) |
| Software and data integrity | CycloneDX SBOM for both stacks, per build |
| Logging and monitoring | Correlation ids, structured logs, audit of allowed **and refused** calls |
| SSRF | Three layers, above |

<details>
<summary><strong>XSS — and the one bypass that was removed</strong></summary>

Angular escapes interpolated content by default.

The `bypassSecurityTrust*` call in the icon component was **removed** when that moved to building
SVG with `createElementNS` instead of parsing an HTML string.

A component that takes a string and trusts it is exactly the thing that later gets handed a value
from an API "just this once".

</details>

<details>
<summary><strong>Traces are not the audit trail, and must not be merged with it</strong></summary>

Two records, two different trades, deliberately kept apart.

| | Audit | Trace |
|---|---|---|
| Holds payloads | **No** | **Yes** — arguments and results |
| Lifetime | Permanent | Expires (default 7 days) |
| Can be deleted | No — a trigger refuses | Yes, and a sweep does so hourly |
| Default | Always on | **Off** |
| To read | `admin.manage` | `admin.manage` |

The audit answers *"did this happen, and was it allowed"*. The trace answers *"what was it given,
and what came back"* — which cannot be answered without storing the arguments. So enabling tracing
is a decision to keep customer data in a second place, bounded by a retention clock that something
actually enforces.

Every row carries its own `ExpiresAt`, stamped when written. Shortening the setting later does not
retroactively extend rows already stored, and lengthening it does not resurrect the promise made
when the data was collected. Expired rows stop being returned the moment they lapse, not at the
next sweep.

</details>

<details>
<summary><strong>Audit immutability — by trigger, not convention</strong></summary>

```sql
CREATE TRIGGER audit_records_no_update BEFORE UPDATE OR DELETE
ON "AuditRecords" FOR EACH ROW EXECUTE FUNCTION audit_records_immutable();
```

**Verified by connecting as the table owner and attempting a `DELETE`.** It was refused.

An audit trail the application can rewrite is a log, not an audit trail.

</details>

## 🔍 Static analysis

CodeQL over C# and TypeScript on every push, `security-and-quality` suite. Findings are **gated in
the build** rather than only published — a private repository cannot publish to the Security tab
without Advanced Security, and a scan nobody reads is a checkbox.

<details>
<summary><strong>Three findings it caught, and what they taught</strong></summary>

| Finding | Lesson |
|---|---|
| `cs/log-forging` | A caller-supplied idempotency key was length-checked but not **character**-checked, so a newline could forge log lines. Now validated against a character set |
| `cs/path-combine` | `Path.Combine` **silently discards** everything before a rooted segment |
| `cs/local-not-disposed` | **Findings need judgement, not obedience.** The obvious fix would have been a bug — disposing that `StreamReader` would have closed the underlying request stream. It takes `leaveOpen: true` instead |

</details>

## What is deliberately not done

| Not done | Why |
|---|---|
| **CSRF tokens** | Stateless bearer tokens, no cookie auth — nothing for a cross-site request to ride on |
| **Rate limiting by IP** | Limits are per **tenant**, which is the unit that actually consumes the model |
| **Secret scanning beyond CI** | Local `.env` is git-ignored and never logged |
