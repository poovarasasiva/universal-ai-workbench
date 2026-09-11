# ADR-012: A workflow engine that owns the limits, not the workflows

Status: Accepted · Date: 2026-09-11

## Problem

The platform runs many kinds of multi-step work: investigate an incident, check an order, answer from documents, research a topic. They differ in orchestration but need identical guarantees — authorization, bounded consumption, durable state, an audit trail, cancellation.

Letting each workflow implement those guarantees means each one can get them wrong.

## Decision

A workflow declares metadata and implements orchestration. The engine does everything else.

**The engine owns:** caller authorization, tool-set construction from the declared allow-list, every limit (steps, tool calls, agent turns, wall clock), state persistence at each transition, timeout, cancellation, and the outcome record.

**A workflow owns:** which steps run, in what order, over what evidence.

A new workflow is a class plus one DI registration. The engine does not change.

## Why the limits live in the engine

A limit each workflow must remember to apply is a limit that will eventually be missed — most likely in the newest workflow, written under time pressure by someone who has not read the others.

Specific choices:

- **Declared capabilities are enforced by omission.** Tools outside a workflow's allow-list are never created and never described to the model. It cannot plan around a capability it cannot see, and the invoker would refuse it anyway. Two independent barriers, neither relying on the prompt.
- **Per-workflow limits may only tighten the configured defaults.** A workflow can restrict itself further but cannot raise its own ceiling, so the deployment-wide bound is real.
- **The step ceiling refuses rather than throws.** At the limit, the right behaviour is to answer with the work already done. Throwing would discard several minutes of model output to enforce a bound that has already done its job.
- **The tool budget is atomic.** Parallel tool calls within one turn share it, and a non-atomic counter would let concurrency quietly buy calls beyond the ceiling.

## Execution model: 202 and poll

A multi-agent run takes minutes — on constrained local hardware, tens of minutes — which is far longer than any sensible HTTP timeout. `POST /api/workflows` returns 202 with an id; work goes to a background queue; the caller polls.

Holding the request open would also bind the run to one connection and lose it when the client disconnects.

The queue is **bounded** and concurrency is **capped**. Work arrives faster than a local model consumes it; an unbounded queue would absorb that silently until memory ran out. Each run holds a model conversation, and a runtime serving several at once slows all of them rather than completing any. A full queue tells the caller the system is saturated, which is the honest answer.

## Why state is durable

The API must stay stateless to scale horizontally, and a run suspended for human approval routinely outlives the process that started it. Every transition is persisted, so status survives a restart and a resumed run does not need the request re-elicited.

Step records carry actor, name, status, a short summary and duration — never model reasoning, which the response contract excludes.

## Alternatives rejected

- **Workflows as free functions with no engine.** Every guarantee becomes a convention.
- **A visual workflow designer.** Large surface area, and the workflows here are code that benefits from types, tests and review.
- **Synchronous execution.** Cannot work: runs exceed HTTP timeouts.
- **An external queue (Service Bus, RabbitMQ).** Real benefits at scale, but this is a modular monolith with a database it already trusts. A bounded in-process channel plus persisted state covers the current requirement without a new operational dependency.

## How it fails

| Failure | Result |
|---|---|
| Caller lacks permission | Refused before any work starts |
| Step limit reached | Workflow answers with what it has |
| Tool budget exhausted | Model gets a refusal as a normal tool result |
| Wall clock exceeded | Marked failed, state persisted, downstream cancelled |
| Caller cancels | Marked cancelled — distinct from failed, which matters when reading history |
| Unexpected exception | Marked failed with a safe message; detail stays in the logs |

Cancellation was verified against the running system: a request to cancel an in-flight run returned 202 and the run moved to `Cancelled`.

## How it is tested

Registry behaviour and budget atomicity (including under 16-way concurrency) are unit-tested. Limit enforcement is observable in the persisted step records of a real run.
