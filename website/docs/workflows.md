---
id: workflows
title: Workflows
sidebar_position: 9
---

# 🔄 Workflows

<div class="in-one-line">
Multi-step runs that coordinate several agents, <strong>persist their state</strong>, and survive
the process that started them.
</div>

## The flow

```mermaid
flowchart TD
    T["▶️ Trigger"] --> W["🔄 Workflow"]
    W --> AG["🤖 Agent"]
    AG --> TL["🔧 Capability"]
    TL --> Q{"High risk?"}
    Q -->|no| CONT["Continue"]
    Q -->|yes| HA["⏸️ Human approval"]
    HA --> CONT
    CONT --> DONE["✅ Complete"]
```

## Why not just a long chat turn

A run takes **minutes** — far longer than any sensible HTTP timeout — and may pause for **hours**
waiting for a person.

```http
POST /api/workflows       → 202 { workflowId, status: "Pending" }
GET  /api/workflows/{id}  → Pending → Running → WaitingForApproval → Completed
```

The work continues whether or not the browser stays open. State is in **PostgreSQL**, not memory.

## The lifecycle

| Status | Meaning |
|---|---|
| `Pending` | Accepted and queued. Not started |
| `Running` | Executing now |
| `WaitingForApproval` | Paused. **Nothing has been changed** — a person must decide |
| `Completed` | Finished successfully |
| `Failed` | Stopped before finishing. `Error` says why |
| `Cancelled` | Stopped deliberately |

### Why it stopped

`Cancelled` alone does not say whether a reviewer rejected it or the requester changed their mind.
A separate **stop reason** does:

| Stop reason | Means | Shown as a fault? |
|---|---|---|
| `Requester` | The person who started it cancelled it | No |
| `Approver` | A reviewer rejected it | **No** — a rejection is a decision, not a failure |
| `Timeout` | Ran past its limit | Yes |
| `Abandoned` | Its process died; reconciliation closed it | Yes |
| `Fault` | Something went wrong | Yes |

<details>
<summary><strong>Why status presentation lives in one shared map</strong></summary>

It used to be a switch in the run list and a *different* switch in the detail page — and they had
already drifted: `Cancelled` was grey in one and missing from the other.

**People learn the colour before they read the word**, so it has to be identical everywhere.

</details>

## The workflows

| Workflow | Does | Pauses |
|---|---|---|
| `general-assistant` | Single-agent chat with tools | no |
| `order-status` | Looks up an order and explains it | no |
| `incident-investigation` | Searches incidents, correlates with orders, summarises | no |
| `order-action` | Acts on an order — cancellation | **yes** |
| `deep-research` | Plans searches, fetches sources, synthesises with citations | no |

:::note The list comes from the registry, not the frontend
It used to be hard-coded in the UI and had already drifted: `deep-research` shipped, was
registered, worked — and was **invisible**, because nobody added a line to a dropdown in another
project.
:::

## Level 2 — deep dive

<details>
<summary><strong>Runs that outlive their process</strong></summary>

If the API stops mid-run, the row stays `Running` **forever** — the only thing that would have
written a final status went away with it. Five such rows sat there for two days before the run list
made them visible.

`StaleWorkflowReconciler` closes them out, bounded by the run's **own timeout**:

```csharp
var timeout = TimeSpan.FromSeconds(_options.CurrentValue.TimeoutSeconds) + Grace;
var cutoff = DateTimeOffset.UtcNow - timeout;
```

That bound is the whole design. Failing every in-flight row at startup is correct for one instance
and **destructive for two** — instance B would fail instance A's live runs every time it booted,
and a rolling deploy would kill work in progress on every release.

`WaitingForApproval` is excluded: that run is not stuck, it is waiting for a person, which can
fairly take days.

</details>

<details>
<summary><strong>An abandoned run has no duration</strong></summary>

The error says the run was **abandoned**, not that the workflow failed — those call for completely
different responses, and without the distinction the orphans read as bugs in `order-status`.

The run list shows a **dash** rather than a duration. `CompletedAt` on those rows records when the
abandonment was *noticed*, not when the work stopped, so subtracting gave **"317m 58s"** — five
hours of work that never happened, in the same column and format as a genuinely slow run.

The flag is **persisted rather than inferred from the error text**, because inference would break
the moment somebody reworded the message — and would be wrong in the same direction as the original
bug.

</details>

<details>
<summary><strong>Polling, and a regression worth knowing about</strong></summary>

Three seconds while a run is live, and **only while something is actually active**. A list that
refreshes forever is a request every few seconds for the life of the tab on a page where nothing is
changing. A run waiting for approval polls every 30 seconds, not every 3 — a human decision does
not arrive in three seconds.

**NG0950.** Polling once started in the component constructor, where a required input is *not yet
bound*. Reading it threw `NG0950`, the catch reported "Request failed", and the retry five seconds
later succeeded — so a perfectly healthy run appeared to fail and then quietly start working.

It now starts from an `effect`, which runs once inputs are bound. That also fixed something
`ngOnInit` could not: Angular reuses the component when only the route parameter changes, so
navigating between runs kept polling the **first** id forever.

</details>

→ [Approvals](./approvals.md) · [Agents](./agents.md)
