# ADR-008: Approvals bound to arguments, not to intent

Status: Accepted · Date: 2026-09-12

## Problem

Some actions are destructive and irreversible. A model can be persuaded into requesting one — by a crafted prompt, a poisoned document, or simply by misreading the situation. A human needs to decide before the effect happens.

The naive version of this is a boolean: "has a human approved this workflow?" That is not enough, and the gap is the whole point of this ADR.

## Decision

**An approval authorises one specific action with one specific set of arguments.**

The approval record stores the canonical arguments *and* their SHA-256 hash. At execution time the invoker hashes the arguments it is about to run and looks for an approval matching that exact hash, for that capability, in that workflow run.

Approving "cancel ORD-1005" therefore cannot authorise "cancel ORD-1001". Without that binding an approval degrades into a general permission slip, and consent obtained for a harmless action would cover a damaging one — which is precisely the manipulation an approval gate exists to stop.

It is a **lookup, not a flag on the invocation context**. A boolean a caller passes can be passed wrongly, and the security of the system would then rest on every call site getting it right. A lookup cannot be fooled by a caller that forgets.

### The conditions, all in the query

```
WHERE WorkflowExecutionId = @run
  AND CapabilityName      = @capability
  AND ArgumentsHash       = @hash
  AND Status              = Approved
  AND ExpiresAt           > now
```

Expressed in the query rather than checked afterwards, so there is no path that reads a row and then forgets to validate part of it.

### Canonical hashing

Object properties are sorted, arrays keep their order, whitespace is dropped. The same logical arguments must hash identically regardless of serialisation order — otherwise an approval would fail against its own action for cosmetic reasons. Equally, any real change to a value changes the hash, which is what makes substitution detectable.

### Single use

An approval is consumed **after** the effect happens, by expiring it. A retry cannot silently repeat a destructive action, and consumption after rather than before means a failed execution does not burn the approval.

### Who may approve

Deciding an approval requires `highrisk.execute` — the same grant needed to perform the action. Someone who could not perform an action must not be able to authorise it, or the approval gate becomes a route around the permission it reinforces.

### Whose identity resumes the run

The **original requester's**, not the approver's. The approver authorised this action; they did not become the person performing it. Resuming under the approver's identity would silently widen what the rest of the workflow could do.

Both identities are audited: the decision is recorded separately from the execution it later authorises, so the trail shows who asked and who permitted.

### Expiry

An approval nobody acted on in time must not become actionable later, when the circumstances that justified it may no longer hold. Expiry is itself a decision.

## Alternatives rejected

- **A boolean "approved" flag on the run.** Approves the *intent*, not the action. A model that obtained consent for one thing could do another.
- **Approving a capability for a session.** Same failure, wider blast radius.
- **Trusting the model to re-state what was approved.** The model is the component being guarded against.
- **Consuming the approval before execution.** A transient failure would burn it and force a human to decide again.
- **Storing only the hash.** The approval becomes unreviewable — a human cannot approve what they cannot read. Both are stored.

## Tradeoffs

- The workflow runs twice: once to request and suspend, once after the decision. That costs a re-run of the cheap steps before the gate. The alternative — keeping a suspended run in memory — cannot survive a restart, and approvals routinely outlive the process that requested them.
- Any change to arguments between request and execution invalidates the approval. That is the intended behaviour, not a limitation.

## How it fails

| Situation | Result |
|---|---|
| No approval yet | Action not performed; run suspends; user told plainly nothing changed |
| Approved, different arguments | Treated as unapproved — new request raised |
| Rejected | Run cancelled, reason recorded |
| Expired | Refused; approval marked expired |
| Decided twice | Conflict — the first decision may already have authorised an execution |
| Approver lacks `highrisk.execute` | Forbidden |

## How it is tested

Unit tests assert that the handler does not run without a grant; that a grant for different arguments does not authorise the action; that property reordering still matches; and that the approval is consumed after execution. Exercised end to end against the running system through the order-cancellation workflow.
