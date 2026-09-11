# ADR-002: Microsoft.Extensions.AI as the application-facing AI abstraction

Status: Accepted · Date: 2026-09-11

## Problem

The application must run free and local against Ollama, and switch to Azure OpenAI or OpenAI by configuration alone. Application code must not contain provider conditionals.

## Decision

Depend on `IChatClient` and `IEmbeddingGenerator<string, Embedding<float>>` from Microsoft.Extensions.AI. Provider construction is confined to `UniversalAIWorkbench.AI.Providers`, reachable only through `AddWorkbenchAi`. Cross-cutting behaviour is applied as delegating clients in one shared pipeline (`AiPipeline`), so it is identical regardless of provider.

We deliberately do **not** wrap `IChatClient` in a bespoke interface of our own.

## Alternatives rejected

- **A custom `ILlmClient` abstraction.** Adds a translation layer with no capability gain, and forfeits the ecosystem middleware (`UseFunctionInvocation`, `UseOpenTelemetry`) that comes for free.
- **Provider SDKs used directly.** Would spread provider conditionals through business logic.
- **Semantic Kernel as the primary abstraction.** Heavier than needed for the non-agentic paths; Microsoft.Extensions.AI is the lower-level contract that SK itself builds on. Agent Framework is used where genuine multi-step agency is required (ADR-003).

## Tradeoffs

- Provider capabilities are not uniform. Structured output, tool calling and vision vary by model, so the abstraction cannot promise parity — hence explicit capability detection via `IModelRouter`, and a `Vision` role that throws rather than silently degrading to a text model.
- Token usage is not reported by every local provider, so token metrics are recorded as optional rather than assumed.

## How it fails

A provider outage surfaces as an exception from the resilience handler after bounded retries. Fallback to a weaker model is configurable, but never automatic for high-risk operations.

## How it is tested

`IChatClient` is an interface, so unit tests substitute a fake client with no network access. Provider wiring is covered by configuration tests asserting that each `AI:Provider` value resolves its client graph without contacting a remote endpoint.
