---
id: database
title: Database
sidebar_position: 6
---

# 🗄️ Database

<div class="in-one-line">
<strong>PostgreSQL is the system of record.</strong> Two other stores exist only for jobs a
relational database is not the best tool for.
</div>

<div class="takeaways">
<div class="takeaways-title">Read this if you only have 2 minutes</div>
<ol>
<li><b>PostgreSQL holds everything that matters</b> — business data, workflow state, approvals, audit.</li>
<li><b>Tenant filtering is applied at the data-access boundary</b>, on every query, automatically.</li>
<li><b>Concurrent updates conflict loudly</b> instead of silently overwriting each other.</li>
<li><b>Audit records cannot be changed</b> — the database itself refuses.</li>
<li><b>Nothing assumes a local database.</b> A managed one needs only a connection string.</li>
</ol>
</div>

## The three stores

| Store | What is stored | Why not PostgreSQL |
|---|---|---|
| 🐘 **PostgreSQL** | Customers, orders, incidents, workflow runs, approvals, audit, quotas, capability policy | — |
| 🧮 **Qdrant** | Vector embeddings for retrieval | Purpose-built similarity search. pgvector would also work and is the obvious consolidation if you want one store |
| ⚡ **Redis** | Idempotency keys, short-lived caches | Expiry as a first-class feature |

**Why PostgreSQL as the record:** transactions, mature tooling, managed options everywhere, and
workflow state that must survive a restart.

## 🔒 Tenant isolation

> **Security principle: every tenant-owned query is constrained by tenant identity before any data
> is returned.**

Enforced at the **data-access boundary**, not by each query's author:

```csharp
builder.Entity<Order>().HasQueryFilter(o => _tenantProvider.TenantId == null
                                         || o.TenantId == _tenantProvider.TenantId);
```

```text
🔌 Request (token carries tenant = acme)
        ↓
🏢 Tenant resolved from the validated token — never a header
        ↓
🗄️ Query filter applied automatically
        ↓
✅ Only acme's rows are returned
```

A developer who forgets a `WHERE` clause **still gets isolation**.

> Isolation that depends on everybody remembering is isolation that will eventually fail.

<details>
<summary><strong>The deliberate exception, and why it is visible</strong></summary>

The `null` case means "no tenant assigned", used only by maintenance that must legitimately cross
tenants — such as the stale-run reconciler. That code calls `AssignSystemContext()` explicitly, so
**crossing the boundary is a visible act** rather than an accidental absence.

</details>

<details>
<summary><strong>Related: path resolution is scoped the same way</strong></summary>

Document storage resolves paths **within the requesting tenant's root**, so a path cannot escape
its tenant.

The detail worth knowing: the port originally took only a URI, and `System.Uri` **normalises `..`
before any check runs** — so a check on the resulting string could be defeated. Taking the tenant id
and resolving inside that tenant's root removes the class of bug rather than patching one instance.

</details>

## 🔀 Concurrency

**Why it matters:** two requests may try to update the same record at the same time.

```text
Request A ──┐
            ├──→ 🐘 PostgreSQL concurrency control ──→ one wins, one is told
Request B ──┘
```

**Real example:** a reviewer approves a paused run at the same moment the reconciler decides it has
timed out. Without a concurrency token, one silently overwrites the other and the run ends in a
state neither party intended.

```csharp
builder.Entity<WorkflowExecution>().Property<uint>("Version").IsRowVersion();
```

Using PostgreSQL's `xmin` system column — no extra column, no manual bump. The second writer gets a
`DbUpdateConcurrencyException` rather than a silent last-write-wins.

## 📋 Audit trail

Every capability call is appended — allowed **and** refused.

```text
Tenant:    acme
User:      alice
Action:    cancel_order
Resource:  ORD-1005
Risk:      HighRiskWrite
Result:    approval_required
Reason:    highrisk.approval_pending
Time:      2026-09-14 10:42 UTC
Correlation: 90a0e81b3d51ba52da90ad21a6b19720
```

Records are written on the application's own write path, so history does not have to be
reconstructed later from logs.

**It is append-only in the database — by trigger, not by convention:**

```sql
CREATE TRIGGER audit_records_no_update BEFORE UPDATE OR DELETE
ON "AuditRecords" FOR EACH ROW EXECUTE FUNCTION audit_records_immutable();
```

**Verified** by connecting as the table owner and attempting a `DELETE`. It was refused. An audit
trail the application can rewrite is a log, not an audit trail.

## 🔧 Migrations and backfills

| Term | Plain meaning |
|---|---|
| **Migration** | Changes the database *structure* safely between application versions — adds a column, an index, a table |
| **Backfill** | Fills in a *new field for records that already exist*, after the structure changed |

```bash
dotnet ef migrations add AddStopReason \
  --project src/UniversalAIWorkbench.Infrastructure \
  --startup-project src/UniversalAIWorkbench.Api
```

Applied at startup in Development, by an **explicit step** in a deployment — a rolling deploy must
not have two versions racing to alter one schema.

<details>
<summary><strong>A backfill worth reading as an example of an honest compromise</strong></summary>

When `Abandoned` was added, five existing rows had already been closed by the reconciler and had
**no way to be identified except the error text it writes**:

```sql
UPDATE "WorkflowExecutions"
SET "Abandoned" = true
WHERE "Status" = 4
  AND "Error" LIKE 'The run did not finish and its process is no longer active.%';
```

Matching on a message is not how one normally identifies rows. It is the only signal those rows
carry, and the alternative was leaving the bug in place **on the exact rows that revealed it**.

The later `WorkflowStopReason` migration follows the same principle: it backfills only what the rows
can **prove** — recovering 1 rejection, 6 abandoned and 9 faults — and leaves the rest `None` rather
than guessing.

</details>

## 💻 Local vs remote

| | Means | Database |
|---|---|---|
| 🏠 **Local** | Your development machine | PostgreSQL in Docker, started by `docker compose` |
| ☁️ **Remote** | A deployed environment | A managed service — Neon, Supabase, Azure Database |

**Why the distinction matters:** the application must not care. Connection strings come from
configuration, never code:

```bash
# .env, git-ignored
ConnectionStrings__Postgres=Host=localhost;Database=workbench;Username=workbench;Password=...
```

In a deployment the same keys arrive as environment variables. A managed PostgreSQL needs only the
connection string changed — plus `SSL Mode=Require`, which most hosted providers enforce.

The one thing that *does* assume local is `docker-compose.yml`, which exists to make the local case
one command.

<details>
<summary><strong>A bug a test caught that inspection did not</strong></summary>

Connection strings may arrive as URIs (`postgres://`, `rediss://`), which are converted to driver
format. TLS should default to required for any non-local host — and did not:

```csharp
// Tracked explicitly rather than asked of the builder. DbConnectionStringBuilder.ContainsKey
// answers "is this a keyword I recognise", not "was it set"...
if (!sslSpecified && !IsLocal(uri.Host)) { builder.SslMode = SslMode.Require; }
```

`ContainsKey` returns true for every keyword the builder recognises, set or not — so the default
never applied. **Reading the code did not reveal it. A test did.**

</details>
