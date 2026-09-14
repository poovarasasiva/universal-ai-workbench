---
id: authorization
title: Authorization
sidebar_position: 11
---

# 🔑 Authorization

<div class="in-one-line">
<strong>Read this page if you read only one.</strong> Everything the platform does on a user's
behalf passes through the three gates below.
</div>

<div class="takeaways">
<div class="takeaways-title">Read this if you only have 2 minutes</div>
<ol>
<li><b>Three independent gates</b> — permission, tenant policy, risk — and a call must clear all three.</li>
<li><b>Each gate can only subtract.</b> Nothing in the system grants access beyond the role.</li>
<li><b>Endpoints are closed unless explicitly opened</b>, by a fallback-deny policy.</li>
<li><b>Policy fails closed.</b> If the store cannot be read, the capability is refused.</li>
<li><b>Refusals are audited as carefully as successes</b>, with a reason code.</li>
</ol>
</div>

## Where a permission is checked

```text
Request
   ↓
👤 Authentication      — who are you?
   ↓
🔑 Authorization       — which permissions do your roles grant?
   ↓
🔒 Permission check    — does this operation's permission appear in them?
   ↓
⚙️ Business operation
```

## The three gates

Every capability call must clear all three. They are independent on purpose — each answers a
different question, so no single mistake opens all of them.

```mermaid
flowchart TD
    M["🧠 Model asks for<br/><code>cancel_order(ORD-1005)</code>"]
    M --> G1{"1️⃣ Permission<br/><small>Does this caller hold order.write?</small>"}
    G1 -->|no| D1["❌ 403 + reason code"]
    G1 -->|yes| G2{"2️⃣ Tenant policy<br/><small>Disabled? Narrowed to roles?</small>"}
    G2 -->|blocked| D2["❌ Refused"]
    G2 -->|allowed| G3{"3️⃣ Risk<br/><small>HighRiskWrite or Critical?</small>"}
    G3 -->|yes| H["⏸️ Pause — approval bound<br/>to these exact arguments"]
    G3 -->|no| X["✅ Deterministic C# runs"]
    H -->|👤 approved| X
```

| Gate | Question | Source | Can it grant? |
|---|---|---|---|
| 1️⃣ **Permission** | Does the caller hold it? | Token claims | — |
| 2️⃣ **Tenant policy** | Has an admin restricted it? | Database, per tenant | **Never. Subtract only** |
| 3️⃣ **Risk** | Is it dangerous? | Capability descriptor | — |

## Roles

The full table lives on [Roles & permissions](./roles-and-permissions.md). The part that matters
here:

**An Analyst holds `order.write` — they can *request* a cancellation. Only an Admin holds
`highrisk.execute` — they can *permit* it.**

> Someone who could not perform an action should not be able to permit it.

## Level 2 — developer deep dive

<details>
<summary><strong>Every permission is a policy, and endpoints are closed by default</strong></summary>

```csharp
foreach (var permission in AllPermissions())
{
    authorization.AddPolicy(permission, policy => policy
        .RequireAuthenticatedUser()
        .RequireClaim(CallerContextResolver.PermissionClaim, permission));
}

// Anything not explicitly anonymous requires an authenticated caller.
authorization.FallbackPolicy = new AuthorizationPolicyBuilder()
    .RequireAuthenticatedUser()
    .Build();
```

The fallback policy matters more than it looks: **an endpoint is closed unless explicitly opened**.
Defaulting to open and remembering to close each one is how something gets left open.

</details>

<details>
<summary><strong>Why capability policy can only subtract</strong></summary>

> **A policy can only take access away. It can never grant it.**

Without that rule `admin.manage` would silently become a master key to every other permission, and
the role mapping underneath would be decoration.

Ticking "Viewer" on a capability does **not** give Viewers access — it adds a condition *on top of*
the permission they must already hold. The screen says so in those words, because an administrator
looking at role chips will otherwise reasonably assume the opposite. Each row ends with the plain
consequence:

> Only Admin — and only if they already hold `order.write`.

</details>

<details>
<summary><strong>It fails closed, and off means off</strong></summary>

**If the policy store cannot be read, the capability is refused** with
`capability.policy_unavailable`.

The uncomfortable choice, and the right one: if a store failure meant "allow", an administrator
would disable a capability, the database would hiccup, and the thing they disabled would start
running again.

| | |
|---|---|
| A capability briefly unavailable | an outage |
| A capability briefly un-disabled | a breach of an explicit instruction |

And a disabled capability is refused **including for the Admin who disabled it**. A switch the
person who flipped it can still walk through is not a control.

</details>

<details>
<summary><strong>What the UI does with a refusal</strong></summary>

A refusal is not a failure, and dressing it as one is its own bug.

Knowledge for a caller without `knowledge.read` does not show a search box that is certain to be
refused. It explains the boundary, and says explicitly that **the answer may well exist** and a
role that may read knowledge would see it.

**"This does not exist"** and **"you may not see this"** are different answers. A system that
conflates them teaches its users to distrust it.

The client-side mirroring is never load-bearing:

```ts
/** True when the caller holds the permission. Mirrors the server check; never replaces it. */
has(permission: string): boolean {
  return this.permissions().includes(permission);
}
```

Deleting every client-side check would make the application ruder, not less secure.

</details>

<details>
<summary><strong>Auditing — refusals as carefully as successes</strong></summary>

Every capability call goes to an append-only table, allowed and refused alike:

| Field | Why |
|---|---|
| `CorrelationId` | Ties the call to the request and the conversation turn |
| `TenantId`, `UserId` | Who |
| `Tool`, `Resource` | What, and on what |
| `Risk` | How dangerous it was considered |
| `Result` | `succeeded`, `denied`, `failed`, `approval_required` |
| `ReasonCode` | **Why** it was refused — the field that makes the trail useful |

A trail that only records what worked cannot answer *"did anyone try?"*.

Changes to capability policy are audited in the same table, because deciding what the platform may
do belongs beside the record of what it did.

</details>

## 🧭 Tenant isolation is a separate axis

| | Decides |
|---|---|
| **Permissions** | *What* you may do |
| **Tenant** | *Whose data* you may do it to |

Enforced by EF Core global query filters — every query, rather than every query somebody
remembered. See [Database](./database.md).

## ✅ Checklist: adding a capability

1. Does it declare the **narrowest** permission that fits?
2. Is its `RiskLevel` honest? `HighRiskWrite` and above require approval automatically.
3. Should it be reachable over MCP? `ExposeViaMcp` is opt-in — `cancel_order` deliberately is not.
4. Does its description tell the model when **not** to use it, as well as when to?
5. Is there a contract test asserting it is refused for a role that should not have it?
