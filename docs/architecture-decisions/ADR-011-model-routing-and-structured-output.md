# ADR-011: Model routing by role, and never trusting model output

Status: Accepted · Date: 2026-09-11

## Problem

A workflow makes many model calls, and they are not equally demanding. Classifying an intent is shallow; determining a root cause is not. Sending every call to the same model either wastes capability on trivial steps or starves the hard ones.

Separately, weaker and cheaper models produce malformed and wrong output more often — which is the whole reason they are cheap. A routing design that ignores this trades correctness for latency.

## Decision

**Callers request a role, not a model.** `Fast`, `Chat`, `Reasoning`, `Vision` map to configured model ids. No model name appears in application code. Unconfigured roles fall back to `Chat`, except `Vision`, which throws rather than silently answering an image question with a text-only model.

**Everything the model emits is validated before use.** `StructuredOutputService` parses against a schema, then validates the result against the type's own DataAnnotations, and returns only a value that passes both. Schema conformance is not correctness: a field can be the right type and still be out of range or empty.

**One repair attempt, not a loop.** On failure the model is told exactly what was wrong and asked once more. If a model cannot produce the shape when told precisely what is wrong, further attempts mostly burn tokens. A deterministic failure the caller can handle beats an unbounded retry that eventually returns something plausible-looking.

## What measurement changed

Routing was configured on hardware with no GPU, and the numbers drove the design:

| | Warm latency |
|---|---|
| `Fast` (qwen2.5:0.5b) | ~0.3s |
| `Chat` (llama3.2) | ~35s |

A ~120x difference on a step that runs on every request. But the same measurement showed the small model classifying **wrongly** in free-form use — "where is my package?" came back as `other`, "my login is failing" as `research`.

So the fast path is not simply trusted. Three things together make it usable, and all three are needed:

1. **A constrained schema**, so it cannot answer in prose.
2. **Worked examples** in the prompt, because label boundaries are not self-evident from names alone.
3. **Escalation to the stronger model** when the result is unusable or the reported confidence is low.

Self-reported confidence is treated as a weak signal only. A small model is poorly calibrated and will report high confidence for a wrong label, so confidence informs escalation and logging — it never gates an action.

If both models fail, routing defaults to the general-assistant workflow, which grants no capabilities. The safest fallback is the one that can read nothing.

## Provider capability is discovered, not assumed

Running this surfaced a concrete limit: Ollama rejected a generated schema outright with *"failed to initialize samplers: failed to parse grammar"*. The cause was a `string?` property producing a `["string","null"]` union type that its grammar compiler does not accept.

Two changes followed:

- **The schema avoids null unions.** "Root cause unknown" is modelled as a required boolean plus a string, not a nullable string. It is also easier for a model to get right — emitting `false` is simpler than emitting `null`.
- **A fallback path.** When a provider rejects a schema, the request is retried asking for JSON in the prompt and parsed manually. Validation afterwards is unchanged, so the result is held to exactly the same standard — only enforcement moves from the decoder to our validator.

This is what "do not promise identical capabilities across providers" means in practice: which JSON Schema constructs a provider accepts is not discoverable up front, so the system degrades rather than fails.

## Alternatives rejected

- **One model for everything.** Simple, but pays reasoning-model latency for intent classification on every request.
- **Model names in code.** Makes provider switching a code change, which is what ADR-002 exists to prevent.
- **Trusting a schema-conformant response.** Type-correct and wrong is the most dangerous output shape, because it passes silently.
- **Retrying until valid.** Unbounded cost, and it converts a clear failure into a slow one.

## How it fails

Every failure mode returns a `Result` failure the caller handles: unparseable output, invalid values, an unsupported schema, a provider outage. No path returns unvalidated model output.

## How it is tested

Routing fallback and the vision-role refusal are unit-tested. Structured-output validation is exercised through the capability and workflow tests. Classification accuracy belongs in the evaluation suite, since it is a quality measure rather than a pass/fail assertion.
