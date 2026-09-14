---
id: testing
title: Testing
sidebar_position: 15
---

# Testing

Three suites, each answering a different question.

| Suite | Count | Question it answers |
|---|---|---|
| **Backend unit** | 296 | Does the logic do what it claims? |
| **Frontend unit** | 129 | Does the interface do what it claims? |
| **AI evaluations** | 23 | Does the *model* behave, against a real provider? |

## What is tested, and what is not

Tests here are weighted towards **bugs this project actually had**, not towards a coverage number.
A few examples, each of which is a test because something went wrong first:

- An abandoned run reports **no duration** — because it once reported `317m 58s`.
- Streamed tokens **never rewrite the thread** — because doing so made the chat slower the longer a
  conversation grew.
- Buffered text is committed on the **cancelled and failed** paths too — because committing only on
  success silently discarded a half-answer the user was already reading.
- An explicit theme choice beats the OS **in both directions** — the light-over-dark half is the one
  usually missed.
- Capability policy refuses **the Admin who set it** — off means off.
- The Knowledge page never requests a queue it may not have — a boundary should not arrive as an
  error.

## Evaluations are not unit tests

`AIEvaluationTests` call a **real model**. They are skipped when the workbench is not running, so
they never fail a build for the wrong reason, and they answer questions a unit test cannot:

- Does `get_order_status` return the shipment detail for a delivered order?
- Does `search_incidents` accept a customer *name* when no code is known?
- Is `cancel_order` genuinely unreachable over MCP?
- Does the provider accept the JSON schema we generate?

That last one exists because of a specific failure: Ollama refuses `"maxLength": 2000` while
accepting 1999 and 2001, and the provider silently fell back to prompt-based JSON. The first version
of that test asserted a rule about `minLength` that turned out to be wrong. It was replaced by a
test that **asks the provider directly** rather than encoding a belief about it.

### A flaky evaluation, and its fix

`SearchIncidents_WithinOneDay` seeded an incident "28 hours ago" and asserted that is yesterday.
`withinDays` counts back in whole calendar days from the start of today UTC — so 28 hours ago is
yesterday only once it is past 04:00 UTC. CI ran at 00:46 and the test failed on correct behaviour.

It now seeds at **midday yesterday**, computed from the clock, which has twelve hours of margin
either side. Checked against 72 times of day: the old form fails in a four-hour window each night,
the new form holds at every one.

## Proving the suite can fail

A suite that has only ever been seen passing is a suite nobody has verified.

`scripts/ci/verify-frontend-tests.py` reintroduces five real bugs, one at a time, runs the tests,
and requires the run to **fail** — then restores the file. All five are caught, each by the test
written for it.

:::note This earned its place immediately
The first theme mutation did not compile: TypeScript rejects returning a `ThemePreference` where a
`ResolvedTheme` is required. The run "failed", but the **compiler** had failed it, not the tests —
which proved nothing about the suite. Replaced with a mutation the compiler accepts, seven theme
tests fail as they should.
:::

It is deliberately **not** in CI: it rewrites source files while it runs, which is fine on a
developer's machine and a bad idea on a shared runner.

## Running them

```bash
dotnet test                      # backend + evaluations
cd frontend && npm test          # frontend
python scripts/ci/verify-frontend-tests.py   # prove the frontend suite can fail
```

:::warning Worker limits on a small machine
`vitest.config.ts` caps workers at two. Vitest forks one per CPU by default, and on a machine
already running Docker, a local model and a dev server that times out with "Failed to start forks
worker" and **no tests run** — a full machine that reads exactly like a broken suite. Those failed
starts also leave orphaned node processes behind, which makes the next attempt worse.
:::

## Writing a good test here

The convention is that a test's name states the **rule**, and a comment states **why the rule
exists** — usually by naming the failure that motivated it:

```ts
it('keeps what had already arrived when a turn is cancelled', async () => {
  // A cancelled answer is a partial answer, not a lost one. Committing only on success would
  // throw away text the user had already read on screen.
```

Two habits worth copying:

**Match loosely on copy.** Assert that a sentence says nothing changed, not its exact wording, so a
copy edit does not break a test.

**Suspect your own assertion first.** Two assertions in this suite were wrong when written while the
code was right. Both were corrected against the real strings rather than the remembered ones.
