# ADR-003: Agent Framework for multi-step work, plain IChatClient for everything else

Status: Accepted · Date: 2026-09-11

## Problem

Some requests are a single question with a single answer. Others need several dependent steps, tools, and a check on the result. Using one mechanism for both either over-engineers the simple case or under-serves the complex one.

## Decision

Two paths, chosen by the shape of the work rather than by the surface it arrives on.

**Plain `IChatClient`** for anything that is one model call: the chat endpoint, intent classification, the analysis step, the validation step. These need no planner, no turn loop, no session and no checkpointing.

**Microsoft Agent Framework (`ChatClientAgent`)** where an agent genuinely has to decide which tools to call and iterate: the data-gathering agents. This is the case the framework earns its cost in — it owns the tool-call loop, the message accumulation and the turn accounting.

Five agents exist, and deliberately not more: Orchestrator, Research, Data, Analysis, Validation. Each owns a genuinely different job. Analysis and Validation are model calls with structured output rather than `ChatClientAgent` instances, because they reason over evidence already collected and have no tools to loop over — wrapping them in agent machinery would add a layer that does nothing.

There is **no ResponseAgent**. Composing prose from an already-structured analysis is deterministic formatting. A model call there could only add claims the analysis does not contain — which is precisely what the validation step just finished checking for.

## Status update, 2026-09-14

Two of the five never made it past the factory. `CreateOrchestratorAgent` and
`CreateResearchAgent`, and the Orchestrator prompt with them, were declared and never called by any
workflow: `deep-research` plans with structured output rather than an orchestrating agent, and
evidence gathering is done by the Data agent. They have been removed.

Three are wired and run: **Data** (tools, loops), **Analysis** and **Validation** (model calls with
structured output). The reasoning above holds for those three; the paragraph claiming five was
describing an intent rather than the code.

## Alternatives rejected

- **Agent Framework for everything, including simple chat.** Adds a turn loop and session machinery to a one-shot completion. On a local model each unnecessary round trip costs tens of seconds.
- **A large agent swarm (one per data source, per document type, and so on).** Every agent is at least one model round trip. A fine-grained mesh mostly produces handoff overhead and more places for an instruction to be misread.
- **A custom agent loop of our own.** Re-implements tool-call accumulation, turn limits and streaming that the framework already handles, with no compensating benefit.

## Why the investigation workflow is sequential

Group chat and handoff orchestrations exist in the framework and were considered. The investigation steps have a real dependency order: you cannot analyse evidence you have not collected, and you cannot validate a conclusion that does not exist. A dynamic orchestration would add coordination turns without changing what has to happen. Data gathering and knowledge retrieval *do* run concurrently, because neither depends on the other.

## Why validation is a separate agent with no tools

Two deliberate constraints:

- **Separate from the author.** A model asked to check its own answer reliably agrees with itself.
- **No tools.** Its job is to judge the evidence it was handed. The ability to go and fetch more would let it rescue a conclusion the collected evidence did not support, turning the reviewer into a second author.

When validation disputes a claim, the reported confidence is capped rather than passed through, since the stated confidence belongs to the agent that wrote the answer.

## Tradeoffs

- Two mechanisms means a judgement call per feature about which to use. The rule — does this need a tool loop? — is simple enough to apply consistently.
- Agents are created per request rather than cached, because each is bound to the tool set of the authenticated caller. A cached agent would carry another caller's permissions. That costs an allocation per request and buys correctness.

## How it fails

Agent turns, tool calls, steps and wall-clock time are all bounded by the engine, not by the framework and not by the prompt. An agent that loops hits a budget and is refused, which it sees as an ordinary tool result telling it to answer with what it has.

## How it is tested

Budgets and registries are unit-tested directly. Agent behaviour is covered by evaluation suites rather than unit tests, since asserting on model prose is a test that fails for the wrong reasons.
