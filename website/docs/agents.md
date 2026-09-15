---
id: agents
title: Agents & tools
sidebar_position: 7
---

# 🤖 Agents & tools

<div class="in-one-line">
An agent is <strong>a model, a system prompt, and a set of capabilities bound to one authenticated
caller</strong>. Built on Microsoft.Extensions.AI and the Agent Framework.
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>The model is an untrusted component.</b> It can ask; it cannot act.</li>
<li><b>Tools are bound per request</b> to one caller — a Viewer's model never sees an Admin's capabilities.</li>
<li><b>Arguments are schema-validated</b> before anything runs.</li>
<li><b>Guardrails run before and after</b> every model call.</li>
<li><b>Progress shown to the user is real</b>, derived from published events — never a timer.</li>
</ol>
</div>

## The contract with the model

The model is an **untrusted component that is good at deciding intent**. It gets exactly two
powers:

1. Produce text.
2. Ask for a **capability by name, with arguments**.

It cannot open a connection, read a file, or reach the network. Everything it asks for is validated
against a JSON schema and then gated.

## What happens when an agent uses a tool

```mermaid
flowchart TD
    R["👤 User request"] --> A["🤖 Agent"]
    A --> I["Understand intent"]
    I --> S["Select capability<br/><small>by name, from its bound set</small>"]
    S --> V["Validate arguments<br/><small>JSON schema</small>"]
    V --> G["🔒 Three gates<br/><small>permission · policy · risk</small>"]
    G --> E["⚙️ Deterministic C# executes"]
    E --> RES["Result"]
    RES --> A2["🤖 Agent"]
    A2 --> F["💬 Final answer"]
```

## ⚙️ An agent is data, not a class

An agent used to be a C# class that composed a prompt, some tools and a loop. A new one meant
editing the product, and the three that existed each implemented their own version of the same
structure.

Now a definition chooses which shape of one structure applies:

| Mode | Shape | For |
|---|---|---|
| `SingleTurn` | One model call, **no tools** | Summarising, classifying, reviewing - work where the answer must not depend on anything the agent went and found |
| `ToolLoop` | A call that may use tools, looping until it answers | Most work. The model decides what it needs; the platform decides whether it may have it |
| `PlanAndExecute` | Decompose, run, evaluate, replan | Goals with real structure - several things to establish, some depending on others |

Choosing wrongly is expensive rather than dangerous: plan-and-execute on a question one lookup would
answer spends several model calls to reach the same place.

### Defined entirely in configuration

```json
{
  "Agents": { "Definitions": [{
    "Name": "order-investigator",
    "Mode": "PlanAndExecute",
    "ModelRole": "Chat",
    "Instructions": "You investigate orders using the tools provided.",
    "Capabilities": ["get_order_status", "get_customer"],
    "Evaluators": ["non-empty", "grounded"],
    "Budget": { "MaxTokens": 2500 }
  }]}
}
```

Then `POST /api/agents/order-investigator/runs` with a goal. No code, no deployment.

### It runs on the workflow engine

An agent run **is** a workflow run. That is the design, not an implementation detail: authorization,
the caller-bound tool set, step and tool-call ceilings, the timeout, persistence per transition, the
journal, checkpointing and one capability gate all apply without being re-implemented.

A runtime with its own loop would have to earn every one of those again, and would drift from them.

## 💰 Budgets only tighten

Every value in a budget is a ceiling, and the engine takes the smaller of it and the deployment's
own limit. That direction is the whole point: budgets live in configuration, and configuration is
what somebody edits when a run keeps stopping short - so a budget that could raise a platform limit
would be a platform limit with an override written next to it.

Tokens are checked **between steps**, never mid-call. A model call cannot be stopped halfway and
refunded, so a boundary is the only honest place to stop.

A run that crosses the line keeps what it established:

```
- Get the status of order ORD-1001.: <full order detail>
- Get the other orders of the customer: not reached

This run stopped at its budget. Everything above was established before it did.
```

:::note Stopping is not failing
A budget interrupt is the platform working. The work up to that point is still good, and discarding
it would make the budget punish the user for a setting they may not have chosen.
:::

## ✅ Evaluators

Checks that run on an answer before it is returned. **Deterministic ones run first and decide the
outcome**; a model-based critic runs after them, and only when one is configured.

That order is the same reasoning that keeps an LLM judge out of the CI gate: a check that can be
talked out of its conclusion is not a gate, and running it first would let it overrule one that
cannot.

| Evaluator | Catches |
|---|---|
| `non-empty` | The run works, every step succeeds, and the final composition comes back empty - which returned as an answer looks like a very short one |
| `grounded` | A run that established nothing and answered as though it had |

`grounded` is deliberately weak, and the weakness is the point. It does not try to decide whether an
answer is *true* - nothing deterministic can. It stays quiet whenever evidence exists, because
judging whether an answer follows from its evidence is exactly the job a deterministic check cannot
do and a critic can.

An evaluator says whether an answer is acceptable. **It never edits one.** An evaluator that could
rewrite the answer would be a second author with none of the first one's evidence.

## 🔑 Tools are bound per request, not per application

```csharp
/// <param name="tools">
/// Capabilities the model may call for this request, already bound to the authenticated caller.
/// Passed per call rather than injected because the tool set is request-scoped: it depends on who
/// is asking and which workflow is active, while this service is a singleton.
/// </param>
```

**A Viewer and an Admin asking the same question are given different tool sets.** The model is
never shown a capability the caller may not use — which removes a whole class of confusing refusals
and stops the schema from leaking what exists.

## 📋 Structured output

Where a decision must be machine-readable, the model is given a **schema** rather than asked to
produce JSON in prose. Every structured response is **validated after deserialisation** — a model
that returns malformed output is a failure to handle, not an exception to throw.

:::warning Two failures worth knowing about
**Ollama refuses `"maxLength": 2000`.** Reproducibly — 1999 and 2001 compile. The failure was
*silent*: the provider fell back to prompt-based JSON, which mostly works, until it does not. Found
by **measurement, not inspection**. There is now an evaluation that asks the provider directly
rather than a unit test asserting a rule somebody believed.

**A missing `[Required]` is invisible.** `Relevant`, `SearchQueries`, `Caveats` and `Confidence`
were absent from the generated schema, so the model never emitted them — and an absent `Relevant`
deserialised to `false`, **silently discarding a correctly-read source**.
:::

## 🛡️ Guardrails

| Where | Checks | Why |
|---|---|---|
| **Input** — before any model sees it | Length limits, injection patterns, history validation | A refused request never reaches a model at all |
| **Output** — before anything reaches a user | Empty completion, leaked tool-call syntax | An empty completion is a *dependency failure*, not an answer |
| **Retrieved content** | Fenced as data | A document will be read as instructions if you let it |

The input check publishes an activity event, so a progress display does not jump from "sent" to
"refused" and make it look like the model's verdict.

## 🖼️ Images

Accepted properly, or refused honestly. There is no third option where an image is half-accepted and
fails later somewhere confusing.

**Off by default, and the default is honest rather than cautious.** The local profile has no vision
model, so accepting an image would mean failing at the model call — which surfaces as a provider
error the caller cannot act on. Refusing up front gives them a reason instead.

### Every check runs on the bytes, never on the label

A declared media type is a **claim made by the caller**, and it travels straight into a provider
request. So the platform reads the decoded bytes and checks them against what was claimed.

| Check | Why it is done this way |
|---|---|
| Magic numbers must match the declared type | Trusting the label is how something that is not an image reaches a decoder |
| Size measured **after** decoding | base64 inflates by about a third, so a limit on the encoded string quietly admits a third more data than it advertises |
| Allow-list of types | Not a deny-list — a deny-list is a guess about what is dangerous |
| A count limit | One request should not carry an album |

:::note Why SVG is not an accepted image
It is a document, not an image: it can carry script and external references. No vision model needs
it, so nothing is lost by refusing it and something real is gained.
:::

## 👁️ Showing the work

The platform publishes what it is doing, over server-sent events:

```text
guardrail   started/succeeded   Checking the request
model       started             qwen2.5:1.5b - 8 tools available
capability  started/succeeded   get_order_status - Order ORD-1001 is Delivered.
model       succeeded           qwen2.5:1.5b - 530 characters
```

The browser maps that to plain language: *Checking the request* → *Working out what to do* →
*Looking up order status* → *Writing the answer*.

:::tip Every stage is real
None is a timer walking through plausible-sounding phrases — which is how this feature usually gets
built, and why users learn to distrust it. **If the platform does something the display cannot see,
the answer is to publish that event, not to guess.**
:::

<details>
<summary><strong>Why the event channel drops events rather than blocking</strong></summary>

The channel is bounded and drops the **oldest** event when full.

This is a progress display, not an audit trail. Losing the twentieth tool call of a runaway loop
costs a line in a panel; blocking the capability that produced it would let a diagnostic feature
stall real work.

</details>

<details>
<summary><strong>The streaming-tools trap</strong></summary>

The streaming endpoint originally had **no tools**. A streamed answer came from the model's memory
while the non-streaming endpoint could look things up — so **the same question got two different
answers** depending on which code path served it.

It was the activity panel that made this obvious: one path showed a capability call, the other
showed nothing. Both paths now receive the same tool set.

</details>

<details>
<summary><strong>Why not an agent abstraction over everything</strong></summary>

`Microsoft.Extensions.AI` already abstracts the provider — `IChatClient` is the same interface for
Ollama and Azure OpenAI. A second abstraction on top would be **a layer whose only job is to call
another layer**.

The Agent Framework is used where multiple agents genuinely coordinate — see
[Workflows](./workflows.md). A single-agent chat turn does not need an orchestrator.

</details>
