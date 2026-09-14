---
id: database
title: Database
sidebar_position: 6
---

# Database

Four stores, each for something it is genuinely better at. PostgreSQL is the system of record.

| Store | Holds | Why not PostgreSQL |
|---|---|---|
| **PostgreSQL** | Customers, orders, incidents, workflow runs, approvals, audit, quotas, capability policy | — |
| **Qdrant** | Vector embeddings for retrieval | Purpose-built ANN search; pgvector would also work and is the obvious consolidation if you want one store |
| **MongoDB** | Document chunks and extracted text | Schemaless chunk payloads that change shape as parsers improve |
| **Redis** | Idempotency keys, short-lived caches | Expiry as a first-class feature |

## Tenant isolation

The single most important line in the data layer:

```csharp
builder.Entity<Order>().HasQueryFilter(o => _tenantProvider.TenantId == null
                                         || o.TenantId == _tenantProvider.TenantId);
```

A global query filter applies the tenant to **every** query against that entity. A developer who
forgets a `WHERE` clause still gets isolation, which is the point — isolation that depends on
everybody remembering is isolation that will eventually fail.

The `null` case is deliberate and narrow: it means "no tenant assigned", used only by maintenance
that must legitimately cross tenants, such as the stale-run reconciler. That code calls
`AssignSystemContext()` explicitly, so crossing the boundary is a visible act rather than an
accidental absence.

:::warning Where this nearly leaked
`IDocumentStorage.OpenAsync` originally took only a URI. `System.Uri` normalises `..` segments
before any check runs, so a path check on the resulting string could be defeated. The port now takes
the tenant id and resolves within that tenant's root.
:::

## Concurrency

PostgreSQL's `xmin` system column as a concurrency token:

```csharp
builder.Entity<WorkflowExecution>().Property<uint>("Version").IsRowVersion();
```

No extra column, no manual bump. Two writers to the same run produce a
`DbUpdateConcurrencyException` rather than a silent last-write-wins.

## The audit trail is append-only in the database

Not by convention — by trigger:

```sql
CREATE OR REPLACE FUNCTION audit_records_immutable() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'AuditRecords is append-only';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER audit_records_no_update BEFORE UPDATE OR DELETE
ON "AuditRecords" FOR EACH ROW EXECUTE FUNCTION audit_records_immutable();
```

Verified by connecting as the table owner and trying a `DELETE`. It was refused. An audit trail the
application can rewrite is a log, not an audit trail.

## Migrations

EF Core migrations, applied at startup in Development and by an explicit step in a deployment.

```bash
dotnet ef migrations add AddSomething \
  --project src/UniversalAIWorkbench.Infrastructure \
  --startup-project src/UniversalAIWorkbench.Api
```

One migration carries a data backfill, and it is worth reading as an example of an honest
compromise. When `Abandoned` was added to `WorkflowExecution`, five existing rows had already been
closed by the reconciler and had no way to be identified except the error text it writes:

```sql
UPDATE "WorkflowExecutions"
SET "Abandoned" = true
WHERE "Status" = 4
  AND "Error" LIKE 'The run did not finish and its process is no longer active.%';
```

Matching on a message is not how one normally identifies rows. It is the only signal those rows
carry, and the alternative was leaving the bug in place on the exact rows that revealed it.

## Local and remote

Connection strings come from configuration, never from code, and never from a checked-in file:

```bash
# .env, git-ignored
ConnectionStrings__Postgres=Host=localhost;Database=workbench;Username=workbench;Password=...
```

In a deployment the same keys arrive as environment variables. A managed PostgreSQL needs only the
connection string changed — plus `SSL Mode=Require`, which most hosted providers enforce.

Nothing in the application assumes the database is local. The one thing that does assume it is
`docker-compose.yml`, which exists to make the local case one command.
