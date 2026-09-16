# ADR-017: A run is a journal in the database, not a task in memory

Status: Accepted · Date: 2026-09-16

## Problem

A run existed in three places that disagreed with each other.

The **queue** was an in-memory `Channel`. A deploy dropped whatever was in it, and the runs came
back later as `Abandoned` - up to `timeout + 5 minutes` after nobody was watching. That alone made
"use it day-to-day" untrue.

The **history** was a row per run with a status on it. It recorded that a run happened, not what it
did, so the only account of a multi-step run was the final answer.

The **resume path** re-executed the workflow from the top. This was safe only by accident: the
approval-gated workflows were short and had no write before their approval point. The first one that
did would repeat that write, and nothing in the design would have stopped it.

Underneath all three is one question the platform could not answer: **where is this run, exactly?**

## Decision: the queue is a table, claimed with `FOR UPDATE SKIP LOCKED`

Queued work is a row. A worker claims one with `SELECT ... FOR UPDATE SKIP LOCKED`, which is the
whole reason a table is sufficient here: without `SKIP LOCKED` concurrent workers serialise on the
oldest row and the concurrency setting becomes decoration.

A claim is a **lease**, not a handover. It records the claimant and an expiry, so a worker that dies
does not take the run with it - the lease lapses and another worker picks it up. A run therefore
survives a deploy by being in the same place it always was.

### Why not a message broker

Because the platform is required to run on a laptop for free, and a broker is a second piece of
infrastructure to install, run, monitor and reason about, bought to solve a problem PostgreSQL
already solves at this scale. The brief rules out Kafka and Service Bus; this is the design that
makes that ruling out cost nothing.

## Decision: every step is written as it happens

A run writes a `WorkflowStep` per step - sequence, actor, name, status, summary, tool, duration -
persisted at each transition rather than accumulated and saved at the end. A run that dies mid-way
leaves a journal explaining how far it got, which is precisely the run whose history matters most.

Resume reads that journal and continues from the first step that has not completed, instead of
starting again. The step is the checkpoint.

One consequence worth naming, because it was found the hard way: the context tracks a single
"current step", and nested work (a sub-agent begun by `delegate_to_agent`) begins steps of its own.
The first working delegation left the parent's step `running` for ever, having completed the
sub-agent's row instead. `IsolateCurrentStep` saves, clears and restores the current step around
nested work - clears, because nested work that finishes a step it never began would otherwise
complete the caller's row on its way past.

## Decision: the journal holds no payloads; the trace does, and expires

The journal and the audit trail record *what happened*. Neither records arguments or results.

That is not an omission. The audit is append-only by database trigger and permanent; putting
customer data in it would place payloads in a record that outlives the retention policy of the
system they came from.

"Why did the agent do that?" still needs the payloads, so they live in a separate
`ExecutionTraceEntry` store with the opposite trade, deliberately: off unless switched on,
deletable, and with an expiry **stored on each row** rather than computed at sweep time - so
changing a setting cannot silently extend the retention of data already collected.

Three stores, three jobs: the audit says an action happened and cannot be edited; the journal says
where the run got to; the trace says what was passed and returned, for a bounded time.

## Consequences

- A deploy no longer abandons in-flight work.
- An approval resume continues rather than re-runs, so a write before an approval point is not
  repeated.
- A run that fails leaves an account of itself rather than a status.
- Replay is possible when tracing is on, and impossible when it is off - which is the correct
  trade for a store holding customer data, and is stated rather than assumed.
- There is one more table and no new infrastructure.

## Verified

- Killing the API with two steps done and restarting it: the journal shows `RunResumed`, then the
  one step that had started but not completed, then `RunCompleted`. The completed step was not
  repeated.
- A delegating run shows all three steps completed, the parent's carrying its own summary.
- `RunJournalContractTests` asserts that a journal entry carries no payload, that a resume is not a
  start, and that every terminal event type ends the stream.

Not covered by a test, and worth saying so rather than implying otherwise: the `SKIP LOCKED` claim
and the append-only trigger are exercised only by running the platform, not by an assertion. Both
are properties of the database rather than of the C#, which is the tier the integration suite
exists for.

See [docs/workflows.md](../workflows.md) and
[ADR-012](./ADR-012-workflow-engine.md).
