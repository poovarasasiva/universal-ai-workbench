# ADR-013: Rate limiting by cost, idempotency before limiting, no silent degradation

Status: Accepted · Date: 2026-09-12

## Problem

Three distinct failure modes, often lumped together:

1. A caller consuming more capacity than intended (accidentally or not).
2. A retried request performing its effect twice.
3. A provider outage taking the platform down with it.

Each needs a different answer, and the wrong answer to one makes the others worse.

## Rate limiting: tier by cost, partition by identity

A health probe, a chat completion and a multi-agent workflow differ by orders of magnitude in the work they provoke. One shared limit is either useless for the cheap path or crippling for it, so limits are tiered:

| Policy | Algorithm | Why that algorithm |
|---|---|---|
| `api` | Sliding window | A fixed window lets a caller spend a full budget at the boundary and another immediately after — double the intended burst at the worst moment |
| `ai` | **Concurrency** | What matters for a model runtime is in-flight work, not arrival rate. Two simultaneous requests to a local model make both slower rather than finishing either sooner |
| `workflows` | Token bucket | Allows a genuine small burst — someone kicks off a few investigations at once — while holding the sustained rate low |
| `mcp` | Sliding window | Machine traffic, steady rate expected |

`ai` being a **concurrency** limiter rather than a rate limiter is the non-obvious choice, and the one that matters most on constrained hardware.

### The partition key is the authenticated identity, never the IP

IP is shared by everyone behind a NAT or corporate proxy, so an IP-keyed limit punishes colleagues for each other's traffic while doing nothing about one authenticated caller with many addresses. It is also trivially varied, and trivially forged via a header if you make the mistake of trusting `X-Forwarded-For`.

Tenant is included alongside user so one tenant cannot exhaust a pool shared with another, and so per-tenant limits stay expressible later without re-keying.

IP is used only for genuinely anonymous endpoints — a deliberately weak last resort, not the scheme.

## Idempotency runs *before* rate limiting

This ordering was wrong in the first implementation, and testing caught it.

A replayed request is **semantically the same operation** as the original, which already paid its token. It provokes no new work — it is a Redis read. Charging it again throttles a correctly-retrying client *faster* than one that retries carelessly without a key, which is exactly backwards.

Anything that is not a replay falls through to the limiter and is charged normally, so the budget still bounds real work. Volumetric floods of replayed keys are a packet-level concern for the ingress or reverse proxy; application rate limiting exists to bound expensive *work*, not traffic.

### Other idempotency decisions

- **Only successful responses are stored.** Replaying a failure would block a legitimate retry of something that never happened — the precise case a retry is for.
- **Keyed by tenant, user, path and key, hashed.** One caller cannot read another's response by guessing a key; two tenants using the same key do not collide; the same key on two operations does not.
- **Replays carry `Idempotency-Replayed: true`.** Without it, a caller cannot distinguish "it worked twice" from "it worked once".
- **Redis-backed**, so a retry landing on a different instance is still recognised. In-memory keeps single-instance development working and is explicitly insufficient for a scaled deployment.
- **24h retention**, covering realistic client back-off and a user returning to a stalled tab, without holding response bodies indefinitely.

## Fallback never degrades silently, and never for high risk

Falling back to a weaker model trades answer quality for availability. Reasonable for a summary; unreasonable for an irreversible action.

- Fallback is **opt-out per call**. A high-risk call fails loudly rather than proceeding on a model the operator did not choose for it.
- **Cancellation is never a fallback case.** The caller asked to stop; retrying elsewhere does work nobody wants.
- A degraded response is **marked** and logged. An answer from a weaker model is a different answer, and a consumer that cannot tell has no way to weigh it.

## Alternatives rejected

- **One global rate limit.** Cannot express that a workflow costs a thousand times a health check.
- **IP-based partitioning.** Punishes shared networks, defeated by a header, useless against one authenticated abuser.
- **Rate limiting before idempotency.** Penalises the retry behaviour idempotency exists to make safe.
- **Caching failed responses.** Turns a transient failure into a permanent one for that key.
- **Automatic fallback everywhere.** Silently answers a destructive request with a weaker model.
- **Retrying non-idempotent operations.** Which is why write capabilities are marked `RequiresIdempotencyKey`.

## How it fails

| Situation | Result |
|---|---|
| Limit exceeded | 429 with ProblemDetails and `Retry-After` |
| Retry with the same key | Original response replayed, marked, no second effect |
| Retry after a failure | Executes normally — the failure was not cached |
| Primary model down, normal call | Fallback used, response marked degraded |
| Primary model down, high-risk call | Fails; no silent degradation |
| Redis unavailable | Idempotency degrades to no-protection rather than failing requests — a correctness risk that is logged, and the reason Redis is a readiness dependency in a scaled deployment |

## How it is verified

Rate limiting exercised against the running system: with `Burst: 3`, requests 1–3 returned 202 and 4–5 returned 429 with `Retry-After: 60`.

Idempotency exercised end to end: one real execution followed by three replays, all returning the **same** workflow id with `Idempotency-Replayed: true`, and exactly one run in the database. Redis confirmed holding the entries with a 24h TTL.

Fallback behaviour is unit-tested, including that a high-risk call refuses to degrade and that cancellation does not trigger it.
