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
