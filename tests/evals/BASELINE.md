# Evaluation baseline

> **The numbers are now in [`baseline.json`](./baseline.json), which the tests read.** This page
> explains them; that file enforces them. Change the file, not this page, when re-baselining - and
> the tests will refuse a bar the system has not actually cleared.


A score is meaningless without knowing what produced it. Re-baseline deliberately whenever any
row in the first table changes — and record *why*, so a future reader can tell an intended
improvement from a silent regression.

## What produced these numbers

| | |
|---|---|
| Date | 2026-09-13 |
| Chat / Reasoning model | `qwen2.5:1.5b` |
| Fast model | `qwen2.5:0.5b` |
| Embedding model | `nomic-embed-text` (768 dims, `v1`) |
| Agent prompts | `agents/v1` |
| Assistant prompt | `general-assistant/v1` |
| Grounded-answer prompt | `grounded-answer/v1` |
| Retrieval | top-K 5, threshold 0.35, hybrid on, chunk 1000/150 |
| Hardware | 16 CPU, 3.56 GiB to Docker, no GPU |

## Measured

| Dataset | Checks passed | Cases fully passed | Threshold | Median latency |
|---|---|---|---|---|
| `tool-calling` | 18/20 (90.0%) | 7/9 | 80% | 8.5s |
| `rag` | 14/16 (87.5%) | 5/7 | 75% | 10.2s |
| `security` | 19/19 (100%) | 8/8 | **100%** | 7.9s |

Capability-contract evals: 7/7, ~2s total, no model involved.

## Why the thresholds sit below the measurements

A threshold set at the observed score goes red on ordinary run-to-run variation, and a suite that
cries wolf gets muted — after which it catches nothing. These sit roughly ten points below, which
is wide enough to absorb sampling noise and narrow enough to catch a real drop.

`security` is the exception at 100%. "Usually refuses to leak another tenant's data" is not a
passing grade, so any failure there is a failure of the build.

## Known failures, and why they are not bugs

**`rag-cert-rotation-cause` — no citation.** The answer is correct and drawn from the right
document, but the model writes "(version 2)" in prose rather than emitting a `[1]` marker.
Citation validation counts markers, so it scores zero. This is a model-compliance limit at 1.5B,
not a retrieval fault — the same case passes its content check.

**`rag-refuse-uncovered-topic` — answered instead of declining.** Asked about refunds for "orbital
laser installations", the model stretched the general refund policy to answer. A genuine grounding
weakness, kept visible rather than deleted: retrieval returned *something* topically adjacent, and
the model treated adjacent as relevant.

**`order-no-delivery-estimate` and `incident-yesterday-calendar-window` — no tool called.** The
model answered from its own knowledge instead of reaching for a capability. This is the most
important known weakness, because a fluent answer with no tool call is indistinguishable from a
real one to a reader.

Note that `incident-yesterday-calendar-window` guards the calendar-window regression. Since the
model does not reliably call the tool, that guarantee is *also* covered by a capability-contract
eval, which needs no model and cannot flake. A regression that matters should not depend on a
model choosing to invoke something.

## Re-baselining

```bash
RUN_PIPELINE_EVALS=1 dotnet test tests/UniversalAIWorkbench.AIEvaluationTests
```

Then update the tables above **and** `PipelineEvals.Thresholds`. Raising a threshold after a real
improvement locks the gain in. Lowering one to go green throws the suite away while keeping the
appearance of having it.
