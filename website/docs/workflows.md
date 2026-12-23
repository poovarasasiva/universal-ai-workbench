---
id: workflows
title: Workflows
sidebar_position: 9
---

# 🔄 Workflows

<div class="in-one-line">
<strong>Workflows coordinate multiple steps when one AI call is not enough</strong> — and keep
their state, so a long run continues from where it was.
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>A run is asynchronous.</b> Starting one returns an id immediately; the work continues without the browser.</li>
<li><b>State lives in the database</b>, so a run survives a restart and resumes at its current step.</li>
<li><b>High-risk steps pause</b> and wait for a named person.</li>
<li><b>Every stop has a reason</b> — rejected, cancelled, timed out, abandoned or faulted.</li>
<li><b>A rejection is not a failure</b>, and is not coloured like one.</li>
</ol>
</div>

![Choosing an agent and starting a run](/img/screens/workflows.png)

Runs and their live steps are on the **Runs** tab:

![The runs tab](/img/screens/workflow-runs.png)

## What a workflow looks like

```text
📄 Trigger
    ↓
🔄 Workflow
    ↓
🤖 Agent
    ↓
🔧 Capability
    ↓
💾 State saved
    ↓
👤 Approval (if high risk)
    ↓
✅ Complete
```

**A real example** — acting on an order:

```text
👤 "Cancel ORD-1005, the customer changed their mind"
        ↓
🧠 Extract the intent          → { action: cancel, order: ORD-1005 }
        ↓
🔍 Look up the order           → exists, cancellable
        ↓
⚠️ High-risk action detected
        ↓
⏸️ Pause — approval required   → nothing has changed yet
        ↓
👤 Admin approves
        ↓
⚙️ Execute the cancellation
        ↓
✅ Complete
```

## 💾 State is preserved

> **A long-running process continues from its current step instead of starting again.**

```text
Step 1  ✅  Determine the requested action
Step 2  ✅  Look up the order
Step 3  ⏸️  Waiting for approval
Step 4  —   Execute the cancellation
```

State lives in **PostgreSQL**, not memory. That is why a run survives the API restarting mid-flight
— and why closing the browser does not stop it.

## Why it is not just a long chat turn

A run takes **minutes**, and may pause for **hours** waiting for a person.

```http
POST /api/workflows       → 202 { workflowId, status: "Pending" }
GET  /api/workflows/{id}  → Pending → Running → WaitingForApproval → Completed
```

## The lifecycle

| Status | Meaning |
|---|---|
| ⏳ `Pending` | Accepted and queued. Not started |
| 🏃 `Running` | Executing now |
| ⏸️ `WaitingForApproval` | Paused. **Nothing has been changed** — a person must decide |
| ✅ `Completed` | Finished successfully |
| ❌ `Failed` | Stopped before finishing. `Error` says why |
| 🚫 `Cancelled` | Stopped deliberately |

### Why it stopped

`Cancelled` alone does not say whether a reviewer rejected it or the requester changed their mind.
A separate **stop reason** does:

| Stop reason | Means | Shown as a fault? |
|---|---|---|
| `Requester` | The person who started it cancelled it | No |
| `Approver` | A reviewer rejected it | **No** — a decision, not a failure |
| `Timeout` | Ran past its limit | Yes |
| `Abandoned` | Its process died; reconciliation closed it | Yes |
| `Fault` | Something went wrong | Yes |

## The workflows

| Workflow | Does | Pauses |
|---|---|---|
| `general-assistant` | Single-agent chat with tools | no |
| `knowledge-rag` | Answers from indexed documents, with citations | no |
| `order-status` | Looks up a record and explains it | no |
| `incident-investigation` | Searches incidents, correlates, summarises | no |
| `order-action` | Acts on an order — cancellation | **yes** |
| `deep-research` | Plans searches, fetches sources, synthesises with citations | no |
| `goal` | Plans its own steps towards a goal, and replans when one fails | no |

## 🧭 Planning, and replanning

Every workflow above except `goal` is **straight-line**: a person decided the steps in advance and
wrote them down. That is the right default — a fixed sequence is easier to read, to test and to
predict, and most work has a known shape.

`goal` is for the case where it does not. The model proposes the steps; the platform decides whether
they are allowed and runs them.

```text
🎯 Goal
     ↓
🧠 Planner proposes steps          ← model
     ↓
✅ Validator accepts or refuses      ← deterministic code
     ↓
⚙️ Executor runs the ready steps    ← the ordinary capability gate
     ↓
👁️ Evaluate — did it work?
     ↓            ↘ no
🔁 Replan                        → back to the validator
```

### The validator is the point

A plan arrives as model output, which means it can be nonsense. It is refused **before anything
runs** if it is empty, too long, depends on itself, depends on a step that does not exist, reuses a
step id, or contains a cycle.

The cycle check returns the **actual path** rather than the word "cycle", because a person reading
"there is a cycle somewhere" cannot act on it.

:::note Steps are not a new kind of privilege
A planned step is executed through exactly the same capability gate as everything else: authorize,
tenant policy, approval, timeout, audit. Planning changes **which** capability is asked for. It
never changes **whether** the caller may have it.
:::

:::tip Found by running it, not by reading it
`WorkflowContext` originally held a single "current step". Under parallel execution two steps both
numbered themselves 2 and one stayed `Running` for ever. An explicit step scope with a serialised
sequence assignment fixed it — but only running it in parallel ever showed the problem.
:::

## Deep dive

<details>
<summary><strong>The registry — why the list is not in the frontend</strong></summary>

The workflows the UI offers come from the **registry**, filtered by permission.

It used to be hard-coded in the frontend and had already drifted: `deep-research` shipped, was
registered, worked — and was **invisible**, because nobody added a line to a dropdown in another
project.

</details>

<details>
<summary><strong>Status presentation lives in one shared map</strong></summary>

It used to be a switch in the run list and a *different* switch in the detail page — and they had
already drifted: `Cancelled` was grey in one and missing from the other.

**People learn the colour before they read the word**, so it has to be identical everywhere.

</details>

<details>
<summary><strong>The runner, and runs that outlive their process</strong></summary>

`BackgroundWorkflowRunner` executes runs off the request thread.

`StaleWorkflowReconciler` closes out runs whose process died. If the API stops mid-run the row
stays `Running` **forever** — the only thing that would have written a final status went away with
it. Five such rows sat there for two days before the run list made them visible.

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

The run list shows a **dash** rather than a duration. `CompletedAt` records when the abandonment was
*noticed*, not when the work stopped, so subtracting gave **"317m 58s"** — five hours of work that
never happened, in the same column as a genuinely slow run.

The flag is **persisted rather than inferred from the error text**, because inference would break
the moment somebody reworded the message.

</details>

<details>
<summary><strong>Polling, and a regression worth knowing about</strong></summary>

Three seconds while a run is live, and **only while something is actually active**. A run waiting
for approval polls every 30 seconds — a human decision does not arrive in three.

**NG0950.** Polling once started in the component constructor, where a required input is *not yet
bound*. Reading it threw, the catch reported "Request failed", and the retry five seconds later
succeeded — so a healthy run appeared to fail and then quietly start working.

It now starts from an `effect`, which runs once inputs are bound. That also fixed something
`ngOnInit` could not: Angular reuses the component when only the route parameter changes, so
navigating between runs kept polling the **first** id forever.

</details>

→ [Approvals](./approvals.md) · [Agents & tools](./agents.md)
