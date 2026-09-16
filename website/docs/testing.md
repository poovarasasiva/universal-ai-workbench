---
id: testing
title: Test strategy
sidebar_position: 16
---

# 🧪 Test strategy

<div class="in-one-line">
<strong>859 automated tests</strong> across logic, the database, the interface and the model
itself — weighted towards bugs this project actually had, not towards a coverage number.
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>859 automated tests</b> across logic, the database, the interface and the model itself.</li>
<li><b>Tests are written for bugs that actually happened</b>, not for a coverage number.</li>
<li><b>Evaluations call a real model</b>, answering questions a unit test cannot.</li>
<li><b>The suite is proven able to fail</b> by reintroducing five real bugs and requiring a failure.</li>
<li><b>A test name states the rule; a comment states why it exists.</b></li>
</ol>
</div>

## The four suites

```mermaid
flowchart LR
    A["🔧 Backend unit<br/><b>596</b>"] --> Q1["Does the logic<br/>do what it claims?"]
    D["🗄️ Integration<br/><b>23</b>"] --> Q4["Does the database<br/>enforce what we claim?"]
    B["🖥️ Frontend unit<br/><b>193</b>"] --> Q2["Does the interface<br/>do what it claims?"]
    C["🤖 AI evaluation<br/><b>47</b>"] --> Q3["Does the model behave,<br/>against a real provider?"]
```

| Suite | Count | Answers | Needs a model? |
|---|---|---|---|
| 🔧 **Backend unit** | **596** | Does the logic do what it claims? | No |
| 🗄️ **Integration** | **23** | Does the database enforce what we claim? | No — Docker, for a real PostgreSQL |
| 🖥️ **Frontend unit** | **193** | Does the interface do what it claims? | No |
| 🤖 **AI evaluation** | **47** (3 opt-in) | Does the *model* behave? | **Yes** — a running stack |

:::note These numbers are real
Counted from the last full run, not estimated. Suites that need infrastructure skip themselves when
it is absent, so they never fail a build for the wrong reason.

The 3 opt-in evaluations call a real model once per case and take minutes. They sit behind
`RUN_PIPELINE_EVALS=1` and **no build is gated on them** — a small local model varies enough that
a bar tight enough to be useful would also be tight enough to cry wolf.
:::

## Run them

```powershell
./scripts/verify.ps1          # all three, plus the mutation check
./scripts/verify.ps1 -Quick   # skip the slow mutation check
```

<details>
<summary><strong>Or one suite at a time</strong></summary>

```bash
dotnet test                                  # backend + evaluations
npm --prefix frontend test                   # frontend
python scripts/ci/verify-frontend-tests.py   # prove the frontend suite can fail
```

</details>

## What gets a test here

Tests are written for **things that actually broke**. Each of these exists because something went
wrong first:

| Rule under test | The bug behind it |
|---|---|
| An abandoned run reports **no duration** | It once reported `317m 58s` |
| Streamed tokens **never rewrite the thread** | Chat got slower the longer a conversation grew |
| Buffered text commits on **cancelled and failed** paths too | Committing only on success discarded a half-answer the user was reading |
| An explicit theme beats the OS **in both directions** | The light-over-dark half is the one usually missed |
| Capability policy refuses **the Admin who set it** | Off must mean off |
| Knowledge never requests a queue it may not have | A boundary should not arrive as an error |

## 🤖 Evaluations are not unit tests

They call a **real model**, and answer questions a unit test cannot:

- Does `get_order_status` return shipment detail for a delivered order?
- Does `search_incidents` accept a customer *name* when no code is known?
- Is `cancel_order` genuinely unreachable over MCP?
- Does the provider accept the JSON schema we generate?

<details>
<summary><strong>That last one exists because of a specific failure</strong></summary>

Ollama refuses `"maxLength": 2000` while accepting 1999 and 2001, and the provider silently fell
back to prompt-based JSON.

The first version of that test asserted a rule about `minLength` that turned out to be **wrong**.
It was replaced by a test that **asks the provider directly** rather than encoding a belief about
it.

</details>

<details>
<summary><strong>A flaky evaluation, and its fix</strong></summary>

`SearchIncidents_WithinOneDay` seeded an incident "28 hours ago" and asserted that is yesterday.

`withinDays` counts back in whole calendar days from the start of today UTC — so 28 hours ago is
yesterday **only once it is past 04:00 UTC**. CI ran at 00:46 and the test failed on correct
behaviour.

It now seeds at **midday yesterday**, giving twelve hours of margin either side. Checked against 72
times of day: the old form fails in a four-hour window each night, the new form holds at every one.

</details>

## 🔬 Proving the suite can fail

> A suite that has only ever been seen passing is a suite nobody has verified.

`scripts/ci/verify-frontend-tests.py` reintroduces **five real bugs**, one at a time, runs the
tests, and requires the run to **fail** — then restores the file. All five are caught, each by the
test written for it.

:::note This earned its place immediately
The first theme mutation did not compile: TypeScript rejects returning a `ThemePreference` where a
`ResolvedTheme` is required. The run "failed", but the **compiler** had failed it, not the tests —
which proved nothing. Replaced with a mutation the compiler accepts, seven theme tests fail as they
should.
:::

It is deliberately **not** in CI: it rewrites source files while it runs, which is fine on a
developer's machine and a bad idea on a shared runner.

:::warning Worker limits on a small machine
`vitest.config.ts` caps workers at two. Vitest forks one per CPU by default, and on a machine
already running Docker, a local model and a dev server, that times out with **"Failed to start
forks worker" and no tests run** — a full machine that reads exactly like a broken suite. Those
failed starts also leave orphaned node processes behind, making the next attempt worse.
:::

## ✍️ Writing a good test here

A test's **name states the rule**; a **comment states why the rule exists**, usually by naming the
failure that motivated it:

```ts
it('keeps what had already arrived when a turn is cancelled', async () => {
  // A cancelled answer is a partial answer, not a lost one. Committing only on success would
  // throw away text the user had already read on screen.
```

**Two habits worth copying:**

1. **Match loosely on copy.** Assert that a sentence says nothing changed, not its exact wording, so
   a copy edit does not break a test.
2. **Suspect your own assertion first.** Two assertions in this suite were wrong when written while
   the code was right. Both were corrected against the real strings rather than remembered ones.

→ [50 manual test scenarios](./test-scenarios.md)
