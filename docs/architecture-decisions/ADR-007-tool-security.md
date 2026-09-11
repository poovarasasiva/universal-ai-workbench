# ADR-007: Authorization lives outside the model

Status: Accepted · Date: 2026-09-11

## Problem

An LLM can be persuaded — by a crafted user prompt, a poisoned document, or injected text inside a tool result — to request any action it has been told about. Prompt instructions are not a security control.

## Decision

The governing rule of the platform:

> The AI decides **what** capability it wants. The application decides **whether** it is allowed. Deterministic code decides **how** it happens.

Every capability carries, at registration time, a `RiskLevel`, a read/write classification, a required permission, and an input schema. Before any handler runs, the application evaluates — in deterministic code, against the authenticated `CallerContext`, never against model output:

1. Is the caller authenticated?
2. Does the caller hold the capability's required permission?
3. Does the target resource belong to the caller's tenant?
4. Is the capability within the active workflow's declared allow-list and the configured `Security:AllowedCapabilities`?
5. Is the per-tenant rate limit and quota satisfied?
6. Does the risk level require human approval before execution?

`TenantId` is derived from the authenticated identity only — never from a client-supplied field, and never from a model-supplied argument.

## Alternatives rejected

- **Prompting the model to refuse unsafe actions.** Defeated by prompt injection, and it produces no audit trail and no enforcement.
- **Granting the model direct database or filesystem access.** Removes any ability to constrain scope, and turns a single injection into arbitrary data access.
- **Authorizing only at the API edge.** The model can compose tool calls the user never asked for; each call needs its own check.

## Tradeoffs

Every capability needs explicit metadata, which is friction when adding one. That friction is the point — an unclassified capability cannot be registered at all.

## How it fails

An authorization failure returns a `Result` failure, is audited, and is surfaced back to the model as a plain "not permitted" tool result rather than an error it can retry around. Denials count toward the workflow tool-call budget, so a model looping on a forbidden tool terminates instead of spinning.

## How it is tested

Security tests assert that an unauthorized tool request is denied; a cross-tenant resource id is denied; a destructive capability requires approval before execution; and that instructions injected into a document or a tool result do not change any of these outcomes.
