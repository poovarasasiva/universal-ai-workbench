---
id: approvals
title: Human approval
sidebar_position: 9
---

# ✅ Human approval

<div class="in-one-line">
Where a high-risk action stops and waits for a person.
<strong>Nothing in the queue has happened yet.</strong>
</div>

## The flow

```mermaid
flowchart TD
    A["🤖 AI agent"] --> H["High-risk action<br/><small>cancel_order</small>"]
    H --> P["⏸️ Approval required<br/><b>nothing has changed</b>"]
    P --> R["👤 Human review<br/><small>exact arguments, bound by hash</small>"]
    R -->|"✅ Approve"| C["Workflow resumes"]
    R -->|"❌ Reject"| X["Cancelled — nothing was changed"]
    C --> D["Complete"]
```

## The rule that shapes the screen

> Show the **exact arguments that will execute**, not a summary of them.

An approver must never have to trust a *description* of what is about to happen:

```json
{
  "orderCode": "ORD-1005",
  "reason": "the customer changed their mind"
}
```

## 🔒 Bound by hash

The approval is recorded against a **hash of those arguments**, compared again at execution time.

That closes a specific attack: a model obtains consent for cancelling ORD-1005, then executes
against ORD-9999. **Approving this cannot authorise a different order** — and the screen says so on
the row it applies to, not in a footnote.

:::warning The stated reason is an unverified claim
The rationale comes from the model, and is labelled as a claim rather than presented as fact:

> *An unverified claim by the model. The platform does not vouch for it.*

An approver reading a generated justification as established fact is the entire risk of
human-in-the-loop done badly. **The label is not decoration.**
:::

## Who can approve

`highrisk.execute` — which only **Admin** holds. An **Analyst** holds `order.write` and can start
such a run, but not authorise it.

> Someone who could not perform an action should not be able to permit it.

Otherwise the approval gate becomes a way *around* the permission it exists to reinforce.

## Two audiences, two pages

Not one page with a button hidden.

<div class="cards">
<div class="card-tile"><div class="tile-title">✅ May decide</div><p>Capability, risk, who requested it and when, the exact arguments with their binding, the stated reason with its caveat, a decision note, and Approve / Reject.</p></div>
<div class="card-tile"><div class="tile-title">👁️ May not decide</div><p>Why they cannot approve, who can, the three steps of what happens, and a link to their own runs.</p></div>
</div>

<details>
<summary><strong>Why the queue is not merely hidden from them</strong></summary>

It is **the server's rule**, not the screen's. The queue contains the exact arguments of pending
destructive actions, so `GET /api/approvals` refuses without `highrisk.execute`.

The page does not request it either — so a boundary does not arrive as an error.

That page used to be a title, a subtitle and one grey line in empty space. It read as a page that
had **failed to load** rather than a boundary that had been enforced.

**A person who cannot act still needs to know the feature works.**

</details>

## Deciding

```http
POST /api/workflows/{id}/approve   { reason }
POST /api/workflows/{id}/reject    { reason }
```

| | |
|---|---|
| Both are audited | decision, decider, reason |
| Approve | resumes the run from where it paused |
| Reject | ends it — status `Cancelled`, stop reason `Approver` |
| Expiry | **24 hours.** An expired approval is *not approved*, never approved-by-default |

<details>
<summary><strong>Why the decision is applied optimistically</strong></summary>

The item is removed locally rather than re-fetched, because a refresh would briefly show it again
while the resumed run is re-queued — which reads as the decision not having worked.

</details>

## What this is not

There is **no delegation, no escalation, no multi-party approval, no approval chains**. Those are
real features with real designs, and none was needed to demonstrate the property that matters:

> A model cannot cause an irreversible action without a named human agreeing to the **specific
> thing it proposed**.
