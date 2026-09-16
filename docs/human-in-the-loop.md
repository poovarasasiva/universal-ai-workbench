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

---

## More than one approver

A policy rule can require several approvals, from people holding a named role. Three things make
that mean something rather than being a number on a screen.

**They must be different people.** One person approving twice is one opinion. This is a unique index
on (approval, approver) rather than a check in code, because two decisions arriving at once would
both pass a read-then-write.

**The run resumes only on the last one.** Approving when others are still outstanding records the
decision and returns; the queue then shows the request needing one fewer person. Resuming on the
first approval would run the action on one signature while the policy screen said two were needed.

**One rejection ends it, whatever the count.** Needing two people to permit something but two to
refuse it would let a single objection be outvoted, which inverts what the second approver is for.

The approvals queue says how many are needed and how many have been given. An approver who cannot
see that clicks once and walks away believing the action has run.

## Correcting the arguments

An approver can change what will run before approving it. Sending a correction does **not** approve
anything, and that is deliberate: an approver who could edit and approve in one action could raise
an amount past the rule that gated it and authorise it in the same click.

Saving a correction:

1. **re-checks it against policy**, so an edit that crosses a threshold brings the stricter terms
   with it rather than inheriting the looser ones the original arguments earned;
2. **discards every approval already given**, because consent was to particular arguments and these
   are not those arguments;
3. **rebinds the hash**, so the grant covers the corrected action and only that one.

The capability layer then executes the corrected arguments rather than the model's. Without that
substitution the edit would be silently discarded — a workflow re-runs from the top after an
approval, so the model proposes its originals again, and the approver would have watched the screen
accept their correction and then seen the original action run.

## When nobody answers

An approval request has a deadline, and the policy rule that demanded it chooses what happens at
that deadline. **None of the choices approve.** A timeout is the absence of a decision, and a system
that read silence as consent would make an unattended queue a rubber stamp.

| Action | What happens | How the run reads afterwards |
|---|---|---|
| `Reject` | The action is refused for want of a decision | Cancelled, stop reason `Approver` |
| `Cancel` | The run is abandoned | Cancelled, stop reason `Timeout` |
| `Escalate` | Raised to an administrator, with one further window | Still waiting, escalation recorded |

Escalation happens **once**. A request that re-escalated on every expiry would extend its own
deadline for ever, which is the same as having none. It also raises the bar rather than lowering it:
widening who may approve after a wait would make ignoring a request a way around the restriction.

Before this existed, an expired approval did nothing at all — the row sat pending and the run sat
waiting for a person who was never coming, indistinguishable in the queue from one still being
considered.

## When the agent is the one who needs something

An agent that cannot proceed without a fact only the requester has calls `ask_user`. The run
suspends into `WaitingForInput` — a state of its own, not `WaitingForApproval`, because the two ask
different people for different things. An approval asks a second person to permit something; a
question asks the requester for something they know. Collapsing them would put questions into the
approvers' queue, where the people who can answer are not the people looking.

**Only the requester may answer.** That is not politeness about whose run it is: the answer is
appended to the input of a run executing under their permissions, so anyone else who could answer
would be able to put chosen text into another person's model context and have it acted on with their
access.

The answer is carried into the resumed run and fenced as information rather than instructions — a
person's text going into a prompt is untrusted content like any other.

**A question nobody answers is closed too**, on `Approvals:QuestionExpiryMinutes` — separate from the
approval deadline because the two wait on different people for different reasons, and a deployment
may reasonably want a question to give up sooner. The run ends `Cancelled` with a `Timeout` stop
reason rather than `Failed`: nothing went wrong, and nothing was changed. The audit entry is
attributed to `system`, because nobody did it.

This matters most where nobody could answer even in principle. A scheduled run executes as
`schedule:<name>`, a service identity no person can sign in as, and only the requester may answer —
so a schedule whose agent asks something produces a run that is unanswerable by construction. It is
now closed with an explanation instead of sitting in the run list for ever.

One measured limitation: on the free local model this is offered and rarely used. Asked an ambiguous
question, `qwen2.5:1.5b` invented an order code rather than calling `ask_user`, and on another run
reported an unrelated order's history with complete confidence. The mechanism is tested; whether a
small model reaches for it is a property of the model.
