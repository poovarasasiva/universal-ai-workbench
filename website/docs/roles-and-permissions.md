---
id: roles-and-permissions
title: Roles and permissions
sidebar_position: 9
---

# Roles and permissions

Roles are coarse and assigned to people. Permissions are fine and checked by code. Nothing in the
application tests a role directly.

## The roles

| Role | Holds | The question it answers |
|---|---|---|
| **Viewer** | `customer.read`, `order.read` | Can I look things up? |
| **User** | + `workflow.execute`, `knowledge.read`, `chat.use` | Can I use the assistant? |
| **Support** | + `incident.write`, `document.write` | Can I record and index things? |
| **Analyst** | + `highrisk.request` | Can I *ask* for something dangerous? |
| **Admin** | + `highrisk.execute`, `admin.manage` | Can I *permit* it, and govern the platform? |

Each role is a superset of the one above it. That is a deliberate simplicity, not an accident: a
lattice of overlapping roles is harder to reason about than a ladder, and nothing here has yet
needed one.

## The split that matters most

`highrisk.request` and `highrisk.execute` are separate permissions, and the separation is the heart
of the model.

An **Analyst** can start a run that cancels an order. It pauses. Only an **Admin** can let it
proceed — and the reason is stated on the approvals screen itself:

> Someone who could not perform an action should not be able to permit it.

Collapse those two permissions into one and the approval gate becomes a way around the permission
it exists to reinforce.

## How a permission is checked

Roles are expanded into permission claims **once**, when the token is validated:

```csharp
foreach (var role in identity.FindAll(ClaimTypes.Role).Select(c => c.Value))
{
    if (options.RolePermissions.TryGetValue(role, out var permissions))
    {
        foreach (var permission in permissions) granted.Add(permission);
    }
}
```

So an authorization check is a claim test with no role logic in it. Every permission is also an
authorization policy, and an endpoint names the permission it needs rather than the roles that
happen to have it — which means adding a role touches configuration, not endpoints.

The fallback policy requires an authenticated caller, so **an endpoint is closed unless explicitly
opened**. Defaulting to open and remembering to close each one is how something gets left open.

## Three gates, not one

A permission is necessary and not sufficient. A capability call also clears:

1. **Tenant policy** — an administrator may have disabled the capability, or narrowed it to
   particular roles. This can only subtract; see [Authorization](./authorization.md).
2. **Risk** — `HighRiskWrite` and `Critical` pause for a human regardless of who is asking.

## What the UI does with them

The frontend mirrors permission checks to avoid offering actions that would be refused. That
mirroring is never load-bearing:

```ts
/** True when the caller holds the permission. Mirrors the server check; never replaces it. */
has(permission: string): boolean {
  return this.permissions().includes(permission);
}
```

Deleting every client-side check would make the application ruder, not less secure.

Where a role cannot do something, the interface says so rather than hiding it. A Viewer opening
Knowledge is told that answering needs `knowledge.read`, that the role does not hold it, and — the
part that matters — that **the answer may well exist**. "This does not exist" and "you may not see
this" are different facts.

## On changing the model

A simpler model has been considered: **Owner** (everything, including billing) and **Admin**
(everything operational). It is not adopted, for a reason worth recording.

The current five roles exist to demonstrate a working authorization model, and the Analyst/Admin
split in particular is what makes human-in-the-loop meaningful rather than decorative. Reducing to
two would remove the only place where "may request" and "may approve" differ — which is the most
interesting property this platform has.

Billing is not implemented, so an Owner role would today differ from Admin in no observable way.
Adding a role whose distinction cannot be exercised is how a permission model becomes fiction.

If billing arrives, Owner becomes worth adding. Until then the model stays as it is, and this
paragraph explains why rather than leaving a future reader to wonder.
