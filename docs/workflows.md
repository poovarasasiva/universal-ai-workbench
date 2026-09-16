# Workflows

A workflow is a plug-in. The engine runs it without knowing what it does.

## The split

**The engine owns** authorization, the tool set, every limit, persistence, timeouts, cancellation and the audit trail.

**A workflow owns** orchestration: which steps, in what order, with what evidence.

Everything that must not be skippable lives in the engine, because a limit each workflow has to remember to apply is a limit that will eventually be missed.

## Adding one

```csharp
public sealed class MyWorkflow : IWorkflow
{
    public WorkflowDefinition Definition { get; } = new()
    {
        Name = "my-workflow",
        Description = "What this does.",
        RequiredCapabilities = new HashSet<string> { "get_customer" },
        RequiredPermission = Permissions.CustomerRead,
        Limits = new WorkflowLimits(MaxSteps: 4, MaxToolCalls: 8)
    };

    public async Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken ct)
    {
        if (!await context.BeginStepAsync("DataAgent", "Look things up", ct))
        {
            return Error.Workflow("workflow.step_limit", "Step limit reached.");
        }

        // ... orchestrate ...

        await context.CompleteStepAsync("Done.", ct);
        return Result<WorkflowResult>.Success(new WorkflowResult { Answer = answer });
    }
}
```

Then `services.AddScoped<IWorkflow, MyWorkflow>()`. No engine change.

## What the declaration buys

`RequiredCapabilities` is not documentation — it is the enforced boundary. Tools outside it are **never created and never described to the model**, so the model cannot plan around a capability this workflow was not reviewed for, and the invoker would refuse it even if it were somehow named.

`Limits` may only tighten the configured defaults, never raise them. A workflow can restrict itself further, so the deployment-wide ceiling stays a genuine bound.

## Limits

| Limit | Enforced by | On breach |
|---|---|---|
| Steps | `BeginStepAsync` returns false | Workflow answers with what it has |
| Tool calls | `ToolCallBudget`, atomic | Model gets a refusal as a normal tool result |
| Wall clock | Linked `CancellationTokenSource` | Run marked failed, state persisted |
| Tool result size | Invoker | Truncated, and the model is told it was |

The step ceiling *refuses* rather than throws, because the right behaviour at the limit is to answer with the work already done, not to discard it.

## Execution model

`POST /api/workflows` returns **202** with an id. A multi-agent run takes minutes — far longer than a sensible HTTP timeout — so work goes to a bounded background queue and the caller polls `GET /api/workflows/{id}`.

The queue is bounded and concurrency is capped. Work arrives faster than a local model consumes it; an unbounded queue would absorb that silently until memory ran out. Each run holds a model conversation, and a local runtime serving several at once slows all of them rather than completing any.

State is persisted at every transition, so a run survives the process that started it. That matters most for approvals, which routinely outlive a request.

## What status exposes

Status returns actor, step name, status, a short summary and duration. It never returns model reasoning — the response contract excludes it, so the transport cannot leak it.

## Current workflows

| Name | Shape | Notes |
|---|---|---|
| `general-assistant` | Single call, no tools | Declares no capabilities, so it can read nothing |
| `knowledge-rag` | Retrieve, answer, cite | Delegates to the shared grounded-answer service |
| `order-status` | Single agent + data tools | No second agent: there is no second perspective to add |
| `incident-investigation` | Multi-agent | Gather (concurrent) → analyse → validate |

## The investigation flow

```
        ┌──────────────────────────────┐
        │  Gather evidence (parallel)  │
        │  DataAgent  │  Retrieval     │
        └──────────────┬───────────────┘
                       │
              no evidence? ──► stop and say so
                       │
                  ┌────▼─────┐
                  │ Analyse  │  structured output, validated
                  └────┬─────┘
                       │
                  ┌────▼─────┐
                  │ Validate │  separate agent, no tools
                  └────┬─────┘
                       │
                  ┌────▼─────┐
                  │ Compose  │  deterministic, no model call
                  └──────────┘
```

Three deliberate properties:

- **No evidence means no analysis.** Handing an empty evidence set to the analysis agent is asking it to invent a cause.
- **The reviewer gets no tools.** It judges what it was handed; fetching more would let it rescue an unsupported conclusion.
- **Composition is deterministic.** The analysis is already structured. A generation step there could only add claims the validation pass just checked for.

---

## Scheduled runs

Work the platform starts on its own, on a cron expression, from the `Schedules` table.

A schedule does exactly one thing when it fires: **it writes the same queue row a person clicking
"run" would**. That is the whole design. Every guarantee the platform makes about runs comes from
the queue — tenancy, authorization, budgets, the audit trail, resumption after a restart — so a
scheduler that invoked agents directly would be a second entrance with none of them, and it would be
the entrance used unattended at three in the morning. It also means scheduled model calls are
metered: the run carries a tenant, so they count against that tenant's allowance like anybody's.

**Identity.** Runs execute as a named service identity with the roles stated on the schedule, not as
whoever created it — their roles get revoked and their account gets closed, and a job still running
under it months later would exercise permissions nobody has reviewed. Stating the roles on the row
makes "what may this job do" answerable without looking anywhere else. A creator cannot give a job
roles they do not hold themselves.

**Time is UTC.** A schedule following local time fires twice on one night a year and not at all on
another — the two nights nobody is watching. A deployment needing local time offsets the expression,
which at least makes the choice visible.

**Cron is parsed by a library.** Schedule arithmetic looks trivial and is not: daylight saving, the
29th of February and "the last Friday of the month" are where hand-rolled versions quietly fire twice
or not at all. A malformed expression disables that schedule rather than throwing, because one bad
row must not stop the sweep handling the others every minute for as long as it exists.

**The due time is advanced before the run is created.** If the run were queued first and the advance
failed, the schedule would still be due and would queue the same work again on every sweep. A missed
occurrence is recoverable; a loop that fills the queue is not.

```
POST /api/schedules        { name, cron, kind: workflow|agent, target, input, runAsRoles }
GET  /api/schedules
DELETE /api/schedules/{id}
```

All three need `admin.manage` — a schedule names the roles its runs execute with, so creating one is
administration rather than ordinary use.

## One agent delegating to another

An agent whose definition lists `SubAgents` can hand a self-contained task to one of them with
`delegate_to_agent`, and gets back what it found.

Three bounds, each closing something the others do not.

**The allow-list is the security bound.** Delegation reaches tools the delegating agent was not
given, so an agent restricted to reading orders that could delegate to one which cancels them can
cancel orders through one level of indirection — with its own capability list still looking intact.
An agent that lists no sub-agents may delegate to nobody, which is the default.

**Depth is the resource bound**, capped at two. Each level multiplies the model calls one request
can make, and a cycle — A delegates to B delegates to A — would do so without limit. Counting depth
is deliberately dumber than detecting cycles: it needs no graph analysis and no agent to behave
well.

**The budget is shared by construction.** The token ledger and the step and tool counts are ambient
to the run, so a sub-agent spends the parent's allowance. Delegation cannot buy a second one.

The caller is unchanged, so a sub-agent reaches nothing the requester could not reach, and a
delegated high-risk action still stops at the approval gate. Each delegation is recorded as a step
of the parent's, so a run's history reads as a tree:

```
1 | manager | Work on the goal | running
2 | manager | Delegate to data | completed   "data answered in 1 step(s)."
3 | data    | Work on the goal | completed   "Answered using 2 tool call(s)."
```

A sub-agent's answer re-enters the parent's context as tool output. It is model-generated text from
a run the parent did not supervise, and the untrusted-content rule applies to it as it does to a
retrieved document.

## Seeing what a day has cost

`/usage` shows today's tokens and spend against whatever limits apply, for the tenant and for the
person looking. The figures come from the same store the quota guard decides on — a screen
computing its own version would eventually disagree with the thing actually stopping the work, and
the disagreement would surface during an incident.

Two distinctions the screen keeps, because collapsing either turns it into a liar:

- **No limit is not a limit of zero.** An unconfigured budget says "no limit set" rather than
  drawing an empty bar, which would read as "you have nothing left".
- **Nothing spent is not nothing priced.** A deployment running on local models spends zero because
  no model has a price, not because nothing ran. The screen says so rather than showing a bare
  `0.00` that looks like a broken meter.

A bar for an allowance already spent is clamped rather than overflowing its container: being over is
reported by the number, and a broken layout on the screen somebody opens when they are already in
trouble helps nobody.
