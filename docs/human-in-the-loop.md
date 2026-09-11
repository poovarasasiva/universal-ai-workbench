# Human-in-the-loop approvals

Destructive actions stop and wait for a person. The design detail that matters is *what* the person is approving.

## An approval authorises one action with one set of arguments

Not "this workflow", not "this capability", not "this session". One action, with the exact arguments that will execute, bound by SHA-256 hash.

Approving **cancel ORD-1005** cannot authorise **cancel ORD-1001**.

That binding is the whole point. Without it an approval becomes a general permission slip, and consent obtained for something harmless would cover something damaging — which is exactly the manipulation the gate exists to prevent.

## Flow

```
  Model requests a high-risk capability
                │
        Authorization pipeline
        (permission + elevated grant)
                │
        Hash the arguments ──► look for a matching approval
                │                         │
           none found                  found
                │                         │
   Record pending approval          Execute
   Run suspends                     Consume approval (single use)
   User told NOTHING changed        Audit
                │
         Human decides
         ┌──────┴──────┐
     approve         reject
        │               │
   Re-run under     Run cancelled
   ORIGINAL         reason recorded
   requester
        │
   Hash matches ──► executes
```

## Why the run executes twice

Once to reach the gate and suspend; once after the decision. Approval state lives in the database, not in the memory of whichever process handled the first request — approvals routinely outlive that process, and often that day.

The cost is re-running the cheap steps before the gate. The alternative, holding a suspended run in memory, cannot survive a restart.

## Rules that are not negotiable

| Rule | Reason |
|---|---|
| Approval matched by argument hash | Approving one action must not authorise another |
| Single use — consumed after execution | A retry must not silently repeat a destructive action |
| Consumed *after*, not before | A transient failure should not burn the approval |
| Expires | An approval nobody acted on must not become actionable later |
| Deciding requires `highrisk.execute` | Someone who could not perform the action must not authorise it |
| Resumes as the **original requester** | The approver authorised the action; they did not become the actor |
| Decision audited separately from execution | The trail shows who asked *and* who permitted |

## Canonical hashing

Object properties sorted, array order preserved, whitespace dropped.

The same logical arguments must hash identically regardless of serialisation order — otherwise an approval would fail against its own action for cosmetic reasons. Any real change to a value changes the hash, which is what makes substitution detectable.

## What the approver sees

```json
{
  "approvalId": "...",
  "workflowExecutionId": "...",
  "capabilityName": "cancel_order",
  "risk": "HighRiskWrite",
  "arguments": "{\"orderCode\":\"ORD-1003\",\"reason\":\"wrong part number\"}",
  "rationale": "The customer ordered the wrong part number.",
  "expectedEffect": "Cancels an order by its order code...",
  "requestedBy": "dev-user",
  "requestedAt": "...",
  "expiresAt": "..."
}
```

The **exact arguments that will execute**, not a summary of them. An approver should never have to trust a description of what is about to happen.

`rationale` comes from the model and is displayed as an unverified claim. The platform does not vouch for it.

## API

```http
GET  /api/approvals                    # the queue
POST /api/workflows/{id}/approve       # approve and resume
POST /api/workflows/{id}/reject        # reject and cancel the run
```

All three require `highrisk.execute`.

## Wording matters

When a run suspends, the user is told:

> Cancelling order ORD-1003 needs approval from an authorised person before it can happen. **Nothing has been changed yet.**

Deliberately fixed text, not model-generated. A model summarising this freely is precisely where *"I have cancelled your order"* gets said about an order that is still active.

The tool result the model receives says the same thing:

```json
{
  "status": "pending_approval",
  "message": "'cancel_order' requires human approval and has NOT been performed.
              Tell the user approval is required; do not claim the action is done."
}
```

## Classify honestly

Over-classifying causes approval fatigue, and an approver who rubber-stamps provides no protection at all. Mark an action high-risk because it is, not because it sounds alarming.
