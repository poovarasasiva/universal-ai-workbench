---
id: approvals
title: Approvals
sidebar_position: 13
---

# Approvals

Where a high-risk action stops and waits for a person. Nothing in the queue has happened yet.

## The rule that shapes the screen

> Show the **exact arguments that will execute**, not a summary of them.

An approver must never have to trust a description of what is about to happen. They see the
canonical arguments, formatted for reading but not reworded:

```json
{
  "orderCode": "ORD-1005",
  "reason": "the customer changed their mind"
}
```

## Bound by hash

The approval is recorded against a hash of those arguments, and the hash is compared again at
execution time.

That closes a specific attack: a model obtains consent for cancelling ORD-1005 and then executes
against ORD-9999. Approving this **cannot** authorise a different order, and the screen says so on
the row it applies to rather than in a footnote — the binding is the reason an approver can trust
what they are reading.

## The stated reason is an unverified claim

The rationale comes from the model, and is labelled as a claim rather than presented as fact:

> *An unverified claim by the model. The platform does not vouch for it.*

An approver reading a generated justification as established fact is the entire risk of
human-in-the-loop done badly. The label is not decoration.

## Who can approve

`highrisk.execute`, which only Admin holds. Analyst holds `highrisk.request` and can start such a
run, but not authorise it.

The reason is stated on the page itself: **someone who could not perform an action should not be
able to permit it**, or the approval gate becomes a way around the permission it exists to
reinforce.

## Two audiences, two pages

Not one page with a button hidden.

**Someone who may decide** gets the evidence and the controls: capability, risk as a severity, who
requested it and when, the exact arguments with their binding, the stated reason with its caveat, a
decision note recorded in the audit trail, and Approve / Reject.

**Someone who may not** gets the reasoning and the process. The queue is not shown to them — that
is the server's rule rather than the screen's, because the queue contains the exact arguments of
pending destructive actions, and `GET /api/approvals` refuses without `highrisk.execute`. The page
does not request it either, so a boundary does not arrive as an error.

What they see instead is why they cannot approve, who can, the three steps of what actually
happens, and a link to their runs — where their own paused run shows as "Waiting for approval".

That page used to be a title, a subtitle and one grey line in empty space. It read as a page that
had failed to load rather than a boundary that had been enforced. **A person who cannot act still
needs to know the feature works.**

## Deciding

```text
POST /api/workflows/{id}/approve   { reason }
POST /api/workflows/{id}/reject    { reason }
```

Both are audited with the decision, the decider and the reason. Approving resumes the run from where
it paused; rejecting ends it.

Approvals expire — 24 hours by default. An expired approval is treated as *not approved*, never as
approved-by-default.

The decision is applied optimistically in the UI and the item removed locally rather than re-fetched,
because a refresh would briefly show it again while the resumed run is re-queued.

## What this is not

It is not a workflow-approval product. There is no delegation, no escalation, no multi-party
approval and no approval chains. Those are real features with real designs, and none of them was
needed to demonstrate the property that matters: **a model cannot cause an irreversible action
without a named human agreeing to the specific thing it proposed.**
