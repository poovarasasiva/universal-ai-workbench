---
id: authorization
title: Authorization
sidebar_position: 8
---

# Authorization

This is the page to read if you only read one. Everything the platform does on a user's behalf
passes through here.

## Three independent gates

A capability call must clear all three. They are independent on purpose — each answers a different
question, and no single mistake opens all of them.

```text
        the model asks for cancel_order(orderCode: "ORD-1005", …)
                             │
   ┌─────────────────────────▼─────────────────────────┐
   │ 1. PERMISSION                                      │
   │    Does this caller hold order.write?              │
   │    From their role, expanded at the token boundary │
   └─────────────────────────┬─────────────────────────┘
                             │ yes
   ┌─────────────────────────▼─────────────────────────┐
   │ 2. TENANT POLICY                                   │
   │    Has this tenant disabled it, or narrowed it     │
   │    to particular roles?                            │
   │    Can only SUBTRACT. Never grants anything.       │
   └─────────────────────────┬─────────────────────────┘
                             │ still yes
   ┌─────────────────────────▼─────────────────────────┐
   │ 3. RISK                                            │
   │    HighRiskWrite or Critical → pause, create an    │
   │    approval bound to these exact arguments         │
   └─────────────────────────┬─────────────────────────┘
                             │ approved by a person
                     deterministic C# runs
```

## Roles and permissions

Roles are coarse and assigned to people. Permissions are fine and checked by code. The mapping
lives in configuration, in one place:

| Role | Permissions |
|---|---|
| **Viewer** | `customer.read`, `order.read` |
| **User** | + `workflow.execute`, `knowledge.read` |
| **Support** | + `incident.write`, `document.write` |
| **Analyst** | + `highrisk.request` — may *request* a dangerous action |
| **Admin** | + `highrisk.execute`, `admin.manage` — may *approve* one |

The split between `highrisk.request` and `highrisk.execute` is the heart of the model. An Analyst
can ask for an order to be cancelled; the run pauses. Only an Admin can let it proceed.

Endpoints declare the permission they need, and every permission is an authorization policy:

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

The fallback policy matters more than it looks: an endpoint is **closed unless explicitly opened**.
Defaulting to open and remembering to close each one is how something gets left open.

## Capability policy can only subtract

A tenant administrator can turn a capability off, or narrow it to particular roles. They cannot
grant anything.

> **A policy can only take access away. It can never grant it.**

Without that rule, `admin.manage` would silently become a master key to every other permission in
the system, and the role-to-permission mapping underneath would be decoration.

Ticking "Viewer" on a capability does **not** give Viewers access. It adds a condition on top of the
permission they must already hold. The screen says so in those words, because an administrator
looking at role chips will otherwise reasonably assume the opposite — and each row ends with the
plain consequence:

> Only Admin — and only if they already hold `order.write`.

### It fails closed

If the policy store cannot be read, the capability is refused with `capability.policy_unavailable`.

The uncomfortable choice, and the right one: if a store failure meant "allow", an administrator
would disable a capability, the database would hiccup, and the thing they disabled would start
running again. A capability briefly unavailable is an outage. One briefly un-disabled is a breach
of an explicit instruction.

### Off means off

A disabled capability is refused **including for the Admin who disabled it**. A switch that the
person who flipped it can still walk through is not a control.

## Where enforcement happens

Every check is server-side. The frontend mirrors some of them to avoid offering actions that would
be refused, and that mirroring is never load-bearing:

```ts
/** True when the caller holds the permission. Mirrors the server check; never replaces it. */
has(permission: string): boolean {
  return this.permissions().includes(permission);
}
```

Deleting every client-side check would make the application ruder, not less secure.

### What the UI does with a refusal

A refusal is not a failure, and dressing it as one is its own bug. Knowledge for a caller without
`knowledge.read` does not show a search box that is certain to be refused — it explains the
boundary, and says explicitly that the answer may well exist and a role that may read knowledge
would see it.

That is the distinction that matters: **"this does not exist"** and **"you may not see this"** are
different answers, and a system that conflates them teaches its users to distrust it.

## Tenant isolation

A separate axis from permissions. Permissions decide *what* you may do; the tenant decides *whose
data* you may do it to.

Enforced by EF Core global query filters, so it applies to every query rather than every query
somebody remembered. See [Database](./database.md).

## Auditing

Every capability call is written to an append-only table — allowed and refused alike:

| Field | Why |
|---|---|
| `CorrelationId` | Ties the call to the request and the conversation turn |
| `TenantId`, `UserId` | Who |
| `Tool`, `Resource` | What, and on what |
| `Risk` | How dangerous it was considered |
| `Result` | `succeeded`, `denied`, `failed`, `approval_required` |
| `ReasonCode` | *Why* it was refused, which is the field that makes the trail useful |

Refusals are audited as carefully as successes. A trail that only records what worked cannot answer
"did anyone try?".

Changes to capability policy are audited in the same table, because deciding what the platform may
do belongs beside the record of what it did.

## Things to check when adding a capability

1. Does it declare the **narrowest** permission that fits?
2. Is its `RiskLevel` honest? `HighRiskWrite` and above require approval automatically.
3. Should it be reachable over MCP? `ExposeViaMcp` is opt-in, and `cancel_order` is deliberately
   not exposed.
4. Does its description tell the model when *not* to use it, as well as when to?
5. Is there a contract test asserting it is refused for a role that should not have it?
