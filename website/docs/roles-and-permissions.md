---
id: roles-and-permissions
title: Roles & permissions
sidebar_position: 12
---

# 🔑 Roles & permissions

<div class="in-one-line">
<strong>Roles</strong> are given to people. <strong>Permissions</strong> are checked by code.
Nothing in the application tests a role directly.
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>Roles are given to people; permissions are checked by code.</b> Nothing tests a role directly.</li>
<li><b>Five roles, 14 permissions</b>, each role a superset of the one above.</li>
<li><b>Request and approve are different permissions</b> — that split is the heart of the model.</li>
<li><b>The UI mirrors checks but never enforces them.</b></li>
<li><b>A boundary is explained, not hidden</b> — "you may not see this" is different from "this does not exist".</li>
</ol>
</div>

## The model

```mermaid
flowchart LR
    U["👤 User"] --> R["🏷️ Role<br/><small>on the token</small>"]
    R --> P["🔑 Permissions<br/><small>expanded once, at validation</small>"]
    P --> C["✅ Capability call"]
```

A role is expanded into permission claims **once**, when the token is validated. After that, every
check in the system is a claim test — there is no role logic anywhere else.

## The five roles

| Role | Adds | Total | Answers |
|---|---|---|---|
| 👁️ **Viewer** | `customer.read`, `order.read` | **2** | Can I look things up? |
| 👤 **User** | `workflow.execute`, `knowledge.read` | **4** | Can I use the assistant? |
| 🛟 **Support** | `incident.read`, `document.read` | **6** | Can I see incidents and documents? |
| 📊 **Analyst** | `incident.write`, `document.write`, `order.write`, `research.execute` | **10** | Can I *request* a change, and research? |
| 🛡️ **Admin** | `customer.write`, `highrisk.execute`, `admin.manage`, `code.execute` | **14** | Can I *permit* it, and govern the platform? |

Each role is a superset of the one above it — a ladder, not a lattice. That is deliberate:
overlapping roles are harder to reason about, and nothing here has needed one yet.

:::warning Corrected
Earlier versions of this page listed `chat.use` and `highrisk.request`. **Neither permission
exists in the code.** The table above is generated from
`IdentityOptions.RolePermissions` and matches it exactly; the permission-count ladder is
2 → 4 → 6 → 10 → 13.
:::

## The split that matters most

**An Analyst can request a cancellation. Only an Admin can let it happen.**

| Role | `order.write` | `highrisk.execute` | Result |
|---|---|---|---|
| Analyst | ✅ | ❌ | Starts the run; it pauses and waits |
| Admin | ✅ | ✅ | Can approve it — theirs or anyone's |

> Someone who could not perform an action should not be able to permit it.

Collapse those two permissions into one and the approval gate becomes a way *around* the
permission it exists to reinforce.

## All 14 permissions

| Permission | Grants |
|---|---|
| `customer.read` / `customer.write` | Read / change customers |
| `order.read` / `order.write` | Read orders / request a change to one |
| `incident.read` / `incident.write` | Read / record incidents |
| `document.read` / `document.write` | Read / upload and index documents |
| `knowledge.read` | Ask questions of the knowledge base |
| `workflow.execute` | Start workflow runs |
| `research.execute` | Web search and page fetch — **costs money per call** |
| `highrisk.execute` | Approve a high-risk action |
| `admin.manage` | Capability policy, audit, platform settings |
| `code.execute` | Run a model-written program in the sandbox — **off unless the deployment enables it** |

<details>
<summary><strong>How a check actually works, in code</strong></summary>

Roles become claims once:

```csharp
foreach (var role in identity.FindAll(ClaimTypes.Role).Select(c => c.Value))
{
    if (options.RolePermissions.TryGetValue(role, out var permissions))
    {
        foreach (var permission in permissions) granted.Add(permission);
    }
}
```

Every permission is also an authorization policy, so an endpoint names **the permission it needs**
rather than the roles that happen to have it. Adding a role is then a configuration change, not an
endpoint change.

The fallback policy requires an authenticated caller, so **an endpoint is closed unless explicitly
opened**. Defaulting to open and remembering to close each one is how something gets left open.

</details>

<details>
<summary><strong>What the UI does with permissions</strong></summary>

The frontend mirrors the checks so it does not offer actions that would be refused. The mirroring
is never load-bearing:

```ts
/** True when the caller holds the permission. Mirrors the server check; never replaces it. */
has(permission: string): boolean {
  return this.permissions().includes(permission);
}
```

Deleting every client-side check would make the application ruder, not less secure.

Where a role cannot do something, the interface **says so** rather than hiding it. A Viewer opening
Knowledge is told that answering needs `knowledge.read`, that their role lacks it, and — the part
that matters — that **the answer may well exist**. "This does not exist" and "you may not see this"
are different facts.

</details>

<details>
<summary><strong>Why there is no Owner role</strong></summary>

A two-role model (Owner for everything including billing, Admin for everything operational) has
been considered and not adopted.

The Analyst/Admin split is what makes human-in-the-loop meaningful rather than decorative.
Reducing to two roles removes the only place where "may request" and "may approve" differ — the
most interesting property this platform has.

Billing is not implemented, so an Owner would today differ from Admin in **no observable way**.
Adding a role whose distinction cannot be exercised is how a permission model becomes fiction.

</details>

## Try it

```bash
curl -X POST http://localhost:5080/api/dev/token \
  -H "Content-Type: application/json" \
  -d '{"tenantId":"acme","userId":"alice","roles":["Analyst"]}'
```

The response lists the permissions granted — because a role name alone does not tell you what a
token can do.
