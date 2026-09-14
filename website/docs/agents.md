---
id: agents
title: Agents and tools
sidebar_position: 9
---

# Agents and tools

Built on `Microsoft.Extensions.AI` and the Agent Framework. An agent here is a model, a system
prompt, and a set of capabilities bound to one authenticated caller.

## The contract with the model

The model is an untrusted component that is good at deciding intent. It gets exactly two powers:

1. Produce text.
2. Ask for a **capability by name, with arguments**.

It cannot open a connection, read a file, or reach the network. Everything it asks for is validated
against a JSON schema and then gated — see [Authorization](./authorization.md).

## Tools are bound per request, not per application

```csharp
/// <param name="tools">
/// Capabilities the model may call for this request, already bound to the authenticated caller.
/// Passed per call rather than injected because the tool set is request-scoped: it depends on who
/// is asking and which workflow is active, while this service is a singleton.
/// </param>
```

A Viewer and an Admin asking the same question are given **different tool sets**. The model is
never shown a capability the caller may not use, which removes a whole class of confusing refusals
and stops the schema from leaking what exists.

## Structured output, and a lesson about it

Where a decision must be machine-readable, the model is given a schema rather than asked to produce
JSON in prose.

:::warning Two failures worth knowing about
**Ollama refuses `"maxLength": 2000`.** Reproducibly — 1999 and 2001 compile. The failure was
silent: the provider fell back to prompt-based JSON, which mostly works, until it does not. It was
found by measurement, not inspection, and there is now an evaluation that asks the provider
directly rather than a unit test asserting a rule somebody believed.

**A missing `[Required]` is invisible.** `Relevant`, `SearchQueries`, `Caveats` and `Confidence`
were absent from the generated schema, so the model never emitted them — and an absent `Relevant`
deserialised to `false`, silently discarding a correctly-read source.
:::

Every structured response is validated after deserialisation. A model that returns malformed or
incomplete output is a failure to handle, not an exception to throw.

## Guardrails

**Input**, before any model sees the text: length limits, prompt-injection patterns, and history
validation. A refused request never reaches a model at all — which is why the check publishes an
activity event, so a progress display does not jump from "sent" to "refused" and make it look like
the model's verdict.

**Output**, before anything reaches a user: an empty completion is a dependency failure rather than
an answer, and leaked tool-call syntax means the model could not do what was asked. Neither should
arrive dressed as a response.

**Retrieved content is fenced.** Text from a document or a web page is untrusted input that a model
will read as instructions if you let it. It is delimited as data before it enters a prompt.

## Showing the work

The platform publishes what it is doing as it happens, over server-sent events:

```text
guardrail   started/succeeded   Checking the request
model       started             qwen2.5:1.5b - 8 tools available
capability  started/succeeded   get_order_status - Order ORD-1001 is Delivered.
model       succeeded           qwen2.5:1.5b - 530 characters
```

The browser maps that to plain language: *Checking the request* → *Working out what to do* →
*Looking up order status* → *Writing the answer*.

Every stage is derived from an event the platform actually published, or from the first token
arriving. None is a timer walking through plausible-sounding phrases — which is how this feature
usually gets built, and why users learn to distrust it. If the platform does something the display
cannot see, the answer is to publish that event, not to guess.

The channel is bounded and drops the oldest event when full. This is a progress display, not an
audit trail: losing the twentieth tool call of a runaway loop costs a line in a panel, while
blocking the capability that produced it would let a diagnostic feature stall real work.

## Streaming and the tools trap

The streaming endpoint originally had no tools. A streamed answer came from the model's memory
while the non-streaming endpoint could look things up — so the same question got two different
answers depending on which code path served it.

It was the activity panel that made this obvious: one path showed a capability call, the other
showed nothing. Both paths now receive the same tool set.

## Why not an agent framework abstraction over everything

`Microsoft.Extensions.AI` already abstracts the provider: `IChatClient` is the same interface for
Ollama and Azure OpenAI. A second abstraction on top would be a layer whose only job is to call
another layer.

The Agent Framework is used where multiple agents genuinely coordinate — see
[Workflows](./workflows.md). A single-agent chat turn does not need an orchestrator.
