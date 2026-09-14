---
id: workflows
title: Workflows
sidebar_position: 12
---

# Workflows

Multi-step runs that coordinate several agents, persist their state, and survive the process that
started them.

## Why they are not just a long chat turn

A workflow run takes minutes — far longer than any sensible HTTP timeout — and may pause for hours
waiting for a person. So starting one returns **`202 Accepted`** with an id, and the work continues
whether or not the browser stays open.

```text
POST /api/workflows          →  202 { workflowId, status: "Pending" }
GET  /api/workflows/{id}     →  poll: Pending → Running → WaitingForApproval → Completed
```

## The lifecycle

| Status | Meaning |
|---|---|
| `Pending` | Accepted and queued. Not started |
| `Running` | Executing now |
| `WaitingForApproval` | Paused. **Nothing has been changed** — a person must decide |
| `Completed` | Finished successfully |
| `Failed` | Stopped before finishing. `Error` says why |
| `Cancelled` | Stopped deliberately |

Every status carries a plain-language meaning in the UI, because `WaitingForApproval` does not tell
a newcomer that nothing has happened yet.

Status presentation lives in **one shared map**. It used to be a switch in the run list and a
different switch in the detail page, and they had already drifted apart — `Cancelled` was grey in
one and missing from the other. People learn the colour before they read the word, so it has to be
identical everywhere.

## The workflows

| Workflow | What it does | Pauses |
|---|---|---|
| `general-assistant` | Single-agent chat with tools | no |
| `order-status` | Looks up an order and explains it | no |
| `incident-investigation` | Searches incidents, correlates with orders, summarises | no |
| `order-action` | Acts on an order — cancellation | **yes** |
| `deep-research` | Plans searches, fetches sources, synthesises with citations | no |

The list the UI offers comes from the **registry**, filtered by permission. It used to be
hard-coded in the frontend and had already drifted: `deep-research` shipped, was registered, worked
— and was invisible, because nobody added a line to a dropdown in another project.

## Runs that outlive their process

If the API stops mid-run, the row stays `Running` forever: the only thing that would have written a
final status went away with it. Five such rows sat there for two days before the run list made them
visible.

`StaleWorkflowReconciler` closes them out, bounded by the run's **own timeout**:

```csharp
var timeout = TimeSpan.FromSeconds(_options.CurrentValue.TimeoutSeconds) + Grace;
var cutoff = DateTimeOffset.UtcNow - timeout;
```

That bound is the entire design. Failing every in-flight row at startup is correct for one instance
and destructive for two — instance B would fail instance A's live runs every time it booted, and a
rolling deploy would kill work in progress on every release. No legitimate run outlives its own
timeout, whoever owns it.

`WaitingForApproval` is excluded: that run is not stuck, it is waiting for a person, which can
fairly take days.

### An abandoned run has no duration

The error text says the run was **abandoned**, not that the workflow failed — those call for
completely different responses, and without the distinction the orphans read as bugs in
`order-status`.

The run list shows a dash rather than a duration for them. `CompletedAt` on those rows records when
the abandonment was *noticed*, not when the work stopped, so subtracting gave "317m 58s" — five
hours of work that never happened, in the same column and format as a genuinely slow run.

The flag is persisted rather than inferred from the error text, because inference would break the
moment somebody reworded the message, and would be wrong in the same direction as the original bug.

## Polling

Three seconds while a run is live, and only while something is actually active — a list that
refreshes forever is a request every few seconds for the life of the tab on a page where nothing is
changing.

:::note NG0950, and a regression worth knowing about
Polling once started in the component constructor, where a required input is **not yet bound**.
Reading it threw `NG0950`, the catch reported "Request failed", and the retry five seconds later
succeeded — so a perfectly healthy run appeared to fail and then quietly start working.

It now starts from an `effect`, which runs once inputs are bound. That also fixed something
`ngOnInit` could not: Angular reuses the component when only the route parameter changes, so
navigating between runs kept polling the first id forever.
:::
