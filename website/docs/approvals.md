---
id: approvals
title: Human approval
sidebar_position: 10
---

# ✅ Human approval

<div class="in-one-line">
Where a sensitive action <strong>stops and waits for a person</strong>.
Nothing in the queue has happened yet.
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>Nothing has changed</b> while an item sits in the queue.</li>
<li>The approver sees the <b>exact arguments</b> that will execute — never a summary.</li>
<li>The approval is <b>bound by hash</b>, so approving one action cannot authorise a different one.</li>
<li>Only <code>highrisk.execute</code> can approve — <b>someone who could not perform an action cannot permit it</b>.</li>
<li>The model's stated reason is labelled an <b>unverified claim</b>, not presented as fact.</li>
</ol>
</div>

![The approval queue](/img/screens/approvals.png)

## The flow

```mermaid
flowchart TD
    A["🤖 AI agent"] --> H["⚠️ High-risk action"]
    H --> P["⏸️ Approval required<br/><b>nothing has changed</b>"]
    P --> R["👤 Human reviewer"]
    R -->|"✅ Approve"| C["Workflow resumes"]
    R -->|"❌ Reject"| X["Cancelled — nothing was changed"]
    C --> D["✅ Complete"]
```

## The three decisions

| Decision | Behaviour | Example |
|---|---|---|
| ✅ **Approve** | The workflow resumes from where it paused | A reviewer confirms the cancellation should go ahead |
| ❌ **Reject** | The action is blocked; the run ends as `Cancelled` with stop reason `Approver` | A reviewer decides the order should not be cancelled |
| ⏰ **Expired** | After 24 hours the approval lapses and is treated as **not approved** | Nobody decided in time — the action never runs |

:::note Expiry is never approval-by-default
An expired approval is *not approved*. The safe direction is the only acceptable direction when
nobody has actually decided.
:::

## Who can approve

**`highrisk.execute`** — held only by **Admin**. An **Analyst** holds `order.write` and can *start*
such a run, but cannot authorise it.

### And not the person who asked

Holding `highrisk.execute` says you may approve. It does not say you may approve **your own**
request.

| Action | Your own request | Someone else's |
|---|---|---|
| ✅ Approve | ❌ Refused — `approval.self_approval_denied` | ✅ If you hold `highrisk.execute` |
| ❌ Reject | ✅ Always — that is withdrawing it | ✅ If you hold `highrisk.execute` |

The gate exists so a **second person** sees the exact arguments before anything irreversible
happens. One person doing both halves is the gate approving itself.

:::note Why it is configurable
`Approvals:AllowSelfApproval` exists because a small deployment may genuinely have one
administrator, and **a control nobody can satisfy gets worked around** — usually by sharing an
account, which is worse than the thing it was avoiding. Turning it on is a deliberate, visible
choice rather than a silent default.
:::

> Someone who could not perform an action should not be able to permit it.

Otherwise the approval gate becomes a way *around* the permission it exists to reinforce.

## What the approver sees

> Show the **exact arguments that will execute**, not a summary of them.

```json
{
  "orderCode": "ORD-1005",
  "reason": "the customer changed their mind"
}
```

An approver must never have to trust a *description* of what is about to happen.

### 🔒 Bound by hash

The approval is recorded against a **hash of those arguments**, compared again at execution time.

That closes a specific attack: a model obtains consent for cancelling ORD-1005, then executes
against ORD-9999. **Approving this cannot authorise a different order** — and the screen says so on
the row it applies to, not in a footnote.

:::warning The stated reason is an unverified claim
The rationale comes from the model, and is labelled as such:

> *An unverified claim by the model. The platform does not vouch for it.*

An approver reading a generated justification as **established fact** is the entire risk of
human-in-the-loop done badly. The label is not decoration.
:::

## Why the queue is not simply hidden

Two audiences, two pages — not one page with a button removed.

<div class="cards">
<div class="card-tile"><div class="tile-title">✅ Someone who may decide</div><p>Capability, risk, who requested it and when, the exact arguments with their binding, the stated reason with its caveat, a decision note, and Approve / Reject.</p></div>
<div class="card-tile"><div class="tile-title">👁️ Someone who may not</div><p>Why they cannot approve, who can, the three steps of what happens next, and a link to their own runs.</p></div>
</div>

**The queue is withheld by the server, not the screen.** It contains the exact arguments of pending
destructive actions, so `GET /api/approvals` refuses without `highrisk.execute`. The page does not
request it either — so a boundary does not arrive as an error.

<details>
<summary><strong>Why the second page exists at all</strong></summary>

It used to be a title, a subtitle and one grey line in empty space. It read as a page that had
**failed to load** rather than a boundary that had been enforced.

**A person who cannot act still needs to know the feature works.**

</details>

## Deciding

```http
POST /api/workflows/{id}/approve   { reason }
POST /api/workflows/{id}/reject    { reason }
```

Both are audited with the decision, the decider and the reason.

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
