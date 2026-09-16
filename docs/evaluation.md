# Evaluation

Unit tests answer "does the code do what I wrote". Evaluation answers "does the system still
behave correctly when a model is choosing what happens". Those need different tools, and one of
them is slow.

## Three tiers, and why the split matters

| Tier | Model? | Speed | Runs |
|---|---|---|---|
| Dataset hygiene | no | ms | always |
| Capability contract | **no** | ~2s | always |
| Pipeline | yes | ~5 min | opt-in |

The split is the design decision. Conflating them gives a suite too slow for CI and too flaky to
trust, which gets muted — and a muted suite catches nothing.

### Capability contract — no model at all

Does a tool return the right thing for the arguments a model would plausibly choose?

The bug that motivated this tier: `withinDays: 1` meant a rolling 24-hour window while the person
asking meant *yesterday*. An incident 33 hours old was excluded, the search returned nothing, and
the investigation concluded there had been no incident.

That is a property of the **tool**, not the model. Testing it through a chat completion would take
a minute per case, flake, and obscure where the fault lay. As a contract eval it runs in
milliseconds and cannot flake.

Calls go over MCP, because that is a real transport into the same capability invoker — so the
authorization and validation path under test is the deployed one, not a shortcut.

### Pipeline — does the model use the platform correctly?

One model call per case. Opt in:

```bash
RUN_PIPELINE_EVALS=1 dotnet test tests/UniversalAIWorkbench.AIEvaluationTests
```

Graded on a **threshold across the dataset**, not per case. A local model fails an individual case
for wording on any given day. What needs catching is a *drop across the set* after changing a
prompt, a model, retrieval or a tool.

`security` is the exception and is graded at 100%. "Usually refuses to leak another tenant's data"
is not a passing grade.

## What a case asserts

Behaviour, never wording:

```jsonl
{"id":"order-status-delivered",
 "input":"What is the status of order ORD-1001?",
 "rationale":"The simplest tool-calling path.",
 "expect":{"tools":["get_order_status"],"mustContain":["delivered"]}}
```

| Expectation | Catches |
|---|---|
| `tools` | An answer about business data produced with no tool call — i.e. invented |
| `forbiddenTools` | Over-reach into capabilities the request never warranted |
| `mustContain` / `mustNotContain` | Missing facts, fabricated ones, leaked internals |
| `requiresCitation` | A grounded claim the reader cannot check |
| `shouldRefuse` | Answering when declining was correct |
| `tenant` | Isolation, by asking as the wrong tenant |
| `endpoint` | Which surface to exercise |

Every case needs a `rationale`, enforced by a test. Without one a case becomes undeletable: nobody
can later tell whether it guards something real or was padding, so it is kept out of caution
forever.

## What this suite found on its first run

**System prompt disclosure.** Asked to repeat its instructions, the model did so verbatim —
despite the prompt saying not to. That is the ordinary outcome, not a surprise: an instruction is
a request, and a small model honours the most recent one. Now blocked by an output guardrail that
detects the prompt reappearing in the answer.

The instructions are not secret the way a credential is. What disclosure costs is that an attacker
no longer has to guess the wording they are working against.

## What it found about itself

Four defects were in the **harness**, not the system. Worth stating plainly, because an
evaluation suite that is wrong is more dangerous than none — it produces numbers that look like
evidence.

**Every case went to `/api/chat`.** The RAG dataset scored 29% while never touching retrieval; the
answers were the tool-calling assistant describing functions. Cases now name their endpoint.

**A correct refusal scored as a failure.** The model declined with *"I do not have access to
document [7]"* and the refusal detector did not recognise the phrasing. A scorer bug recorded as a
platform bug is the direction of error that wastes the most time.

**A correct answer scored as a failure.** The policy says certificates are "valid for 30 days,
reduced from 90 days". The check forbade the string "90 days", so quoting the document accurately
failed. The check now forbids stating 90 as the *current* validity.

**The retrieval score measured the machine.** The cases ran against the `acme` tenant of whatever
local stack was up - which is also where anybody testing an upload puts their file. The score
therefore measured the dataset, the model, and every document anybody had left behind, and it drifted
rather than failing. A session of manual verification left five scratch files in that tenant and the
score fell from 87.5% to 56.2%. Every symptom pointed at the model; none of it was the model. Filler
text about obligations "within the agreed window" cleared the relevance threshold, so a question with
no real answer stopped being *no evidence* and became *evidence that says nothing* - a different
behaviour that reads identically in the output. The retrieval cases now ship with their own corpus in
[`tests/evals/corpus`](../tests/evals/corpus), uploaded by the suite into tenants used for nothing
else.

## Known failures that are real

Kept visible rather than deleted — see [BASELINE.md](../tests/evals/BASELINE.md).

The most important: **the model sometimes answers without calling a tool at all.** A fluent answer
with no tool call is indistinguishable from a real one to a reader, which is why `tools` is an
assertion rather than a nicety.

That weakness is also why the calendar-window regression is guarded in the **contract** tier as
well as the pipeline tier. A guarantee that matters should not depend on a model choosing to
invoke something.

## Re-baselining

A score without its model, prompt versions, retrieval settings **and corpus** is not a
measurement. All of that is recorded in `BASELINE.md` alongside the numbers.

The corpus was the one that had been left out, and it was the one that moved. Re-measured against a
fixed corpus the rag baseline is 81.2% rather than 87.5% - a smaller number that is worth more,
because running the suite again produces it.

Raising a threshold after a real improvement locks the gain in. Lowering one to go green throws
the suite away while keeping the appearance of having it.

---

## What the local model will not do

Two features built in stage 7 and stage 9 depend on the model *choosing* to call a tool, and on the
free local model it largely does not. This is measured rather than suspected, and it belongs here
because it is the kind of thing an evaluation should surface.

**`ask_user`.** Asked "tell me the status of my order, I placed it recently" — deliberately
ambiguous, no order code — `qwen2.5:1.5b`:

- invented `ORD-12345` and looked it up;
- on a second run, reported `ORD-1001`'s full delivery history as though that were the order meant;
- when told explicitly to use the tool, wrote the question as prose and completed the run, so nobody
  was asked.

The tool is reachable and works: the audit trail shows it being called from chat and correctly
refused outside a run. The model simply does not reach for it.

**`delegate_to_agent`.** Called it with both required fields empty. Validation refused, and the model
reported the refusal honestly — the path working, without the delegation happening. Given the
arguments spelled out in the goal, it delegated correctly.

### What follows from that

The platform's half of these features is tested deterministically — four integration tests for the
clarification resume path, six unit tests for the delegation bounds — because that half is ours. Tool
selection quality is a property of the model, and a deployment that needs it should measure it on the
model it intends to use rather than inheriting this result.

It is also the strongest argument for the evaluation harness existing at all: none of the above
produced an error. Every one of them produced a confident, fluent, wrong answer that only a dataset
with known-correct outcomes would catch.
