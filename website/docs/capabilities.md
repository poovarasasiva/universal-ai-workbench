---
id: capabilities
title: Capabilities
sidebar_position: 8
---

# 🔧 Capabilities

<div class="in-one-line">
A capability is <strong>the only way anything happens</strong>. A C# class with a name, a
description, a JSON schema, a required permission, and a risk level.
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>A capability is the only way anything happens.</b> There is no other path from model to data.</li>
<li><b>Nine exist today</b>, eight read-only and one that changes data.</li>
<li><b>Risk level decides approval automatically</b> — nobody has to remember to add a check.</li>
<li><b>The description is a prompt</b>: saying when <i>not</i> to use a capability matters as much as when to.</li>
<li><b>MCP exposure is opt-in</b>, because an external client is a different trust context.</li>
</ol>
</div>

## The ten capabilities

| Capability | Risk | Permission | MCP |
|---|---|---|---|
| `get_order_status` | <span class="badge-pill badge-read">read</span> | `order.read` | ✅ |
| `get_customer_orders` | <span class="badge-pill badge-read">read</span> | `order.read` | ✅ |
| `search_orders` | <span class="badge-pill badge-read">read</span> | `order.read` | ✅ |
| `get_customer` | <span class="badge-pill badge-read">read</span> | `customer.read` | ✅ |
| `search_customers` | <span class="badge-pill badge-read">read</span> | `customer.read` | ✅ |
| `search_incidents` | <span class="badge-pill badge-read">read</span> | `incident.read` | ✅ |
| `web_search` | <span class="badge-pill badge-read">read</span> | `research.execute` | ❌ |
| `fetch_page` | <span class="badge-pill badge-read">read</span> | `research.execute` | ❌ |
| `cancel_order` | <span class="badge-pill badge-danger">high risk</span> | `order.write` | ❌ |
| `run_code` | <span class="badge-pill badge-write">low-risk write</span> | `code.execute` | ❌ |

:::note Why four are not on MCP
An external MCP client is a **different trust context** from a signed-in user in the product.
`cancel_order` changes data; `web_search` and `fetch_page` spend money and point this deployment's
network position at destinations chosen from a model's reading. `run_code` is the one
capability that executes something a model wrote rather than something a person wrote, and it
is the last one to hand to an external client.
:::

## 🧪 `run_code` — the sandbox, and why it is off by default

Every other capability is a fixed piece of C# that the model may ask for **by name**. `run_code`
is the exception: it runs a Python program the model itself wrote. That is a genuinely different
kind of thing, so it is switched off unless three separate decisions are made.

**Why have it at all.** Some questions are arithmetic, and a language model is a poor calculator.
Computed fields solve that where the question is known in advance (see below); this is the same
answer where it is not.

**Three locks, all of which must be opened deliberately:**

| Lock | Default |
|---|---|
| `CodeExecution:Enabled` in configuration | `false` |
| The caller must hold `code.execute` | Admin only |
| A Docker daemon must be reachable | not assumed |

**What the sandbox actually enforces.** Each of these is verified by a test that runs against a
real Docker daemon rather than a mock — a mocked runner would only prove the flag was passed:

| Property | How | Proven by |
|---|---|---|
| No network | `--network none` | a snippet opening a socket fails |
| Nothing written to disk | `--read-only` | a snippet writing `/` fails |
| Scratch space still works | `--tmpfs /tmp` (in memory, counted against the memory cap) | a snippet writing `/tmp` succeeds |
| Not root | `--user 65534:65534` | `os.getuid()` returns `65534` |
| Bounded memory | `--memory` **and** `--memory-swap` | a 1.6 GB allocation is killed |
| Bounded processes | `--pids-limit` | a fork loop is refused at the cap |
| Bounded time | wall clock, enforced by us | a 60 s sleep is killed at its deadline |
| Bounded output | capped while reading | a printing loop does not fill the API's memory |

:::tip The detail that matters most
The program travels to Docker **on stdin, never on a command line**. Every argument is fixed in
code or comes from configuration. If model output could reach the argument list, a snippet could
rewrite the very flags meant to contain it — mount the host filesystem, restore the network,
remove the memory cap — and the sandbox would be a suggestion rather than a boundary.
:::

:::note Honest about the limits
Wall clock is measured **including container start**, so a one-line program still takes a second
or two. And running this at all requires the API process to reach a Docker daemon; in a
containerised deployment that means mounting the socket, which hands the container control of the
host daemon. That is a larger grant than the feature is worth for most deployments — which is as
much of the reason it is off by default as anything else.
:::

## Defining one

```csharp
public sealed class GetOrderStatusCapability : ICapability
{
    public CapabilityDescriptor Descriptor => new()
    {
        Name = "get_order_status",
        Description = "Looks up one order by its order code, returning status, dates and totals. "
                    + "Use when the caller names a specific order. Not for searching by customer.",
        RequiredPermission = Permissions.OrderRead,
        Risk = RiskLevel.Read,
        ExposeViaMcp = true,
        InputSchema = /* JSON schema */,
    };

    public async Task<Result<object>> ExecuteAsync(JsonElement arguments, CallerContext caller, …)
}
```

| Field | Carries |
|---|---|
| **Name** | What the model asks for, and what appears in the audit trail |
| **Description** | **This is a prompt.** The only thing telling the model when to reach for this — so saying what it is *not* for matters as much as what it is for |
| **RequiredPermission** | The narrowest that fits |
| **Risk** | Decides whether approval is needed. `HighRiskWrite`+ pauses automatically — nobody has to remember a check |
| **ExposeViaMcp** | Opt-in, never default |

## Risk levels

| Level | Meaning | Approval |
|---|---|---|
| `Read` | Reads data, changes nothing | No |
| `LowRiskWrite` | Writes, nothing costly to undo | No |
| `HighRiskWrite` | Hard to reverse | **Yes** |
| `Critical` | Consequential and effectively irreversible | **Yes** |

<details>
<summary><strong>Why the UI shows risk three different ways</strong></summary>

A phrase, a colour, and a four-segment severity bar — three redundant signals, so the scale
survives colour-blind vision.

`HighRiskWrite` in a table cell was a **type name that had leaked into an interface**: not a phrase
anyone says, and four similar-length words give the eye nothing to compare in the one column where
difference matters most.

</details>

## 🧮 Computed fields, and why they exist

> A capability should return **facts the caller needs**, not raw material for arithmetic.

`get_order_status` originally returned three ISO-8601 timestamps and left the subtraction to the
model. Asked *"how many days did this order take?"*, a 1.5B model produced a paragraph of correct
facts **with no number in it** — twice, differently.

```csharp
/// Calendar days, not elapsed hours: the gap between the 21st and the 27th is six days whatever
/// time of day each happened.
public int? DaysFromOrderToDelivery =>
    DeliveredAt is null ? null
        : DateOnly.FromDateTime(DeliveredAt.Value.UtcDateTime).DayNumber
          - DateOnly.FromDateTime(PlacedAt.UtcDateTime).DayNumber;
```

| Lesson | |
|---|---|
| **Do the arithmetic in code** | A model that *has* the number will use it; one that must derive it may not |
| **Normalise to UTC first** | Or the same instant in two time zones gives two answers |
| **Same-day returns 0, not null** | Zero is an answer; null reads as unknown |

And the description **must name the computed fields** — a field the model does not know about is a
field it cannot use.

## ⚙️ Administration

The Capabilities screen answers one question per role: what it **can do**, what **needs approval**,
and what it **cannot do**. Everyone can read it; only `admin.manage` can change it. Everything
there can only **take access away** — see [Authorization](./authorization.md). Admin is never
removed from a tool's role list, so an administrator cannot lock themselves out by editing roles.

![Capabilities seen as one role](/img/screens/capabilities.png)

Compare every role side by side:

![The role comparison table](/img/screens/capabilities-compare.png)

Open a tool to turn it off, change its roles, or add a rule:

![The side panel for Cancel order](/img/screens/capabilities-detail.png)

<details>
<summary><strong>Two deliberate interface decisions</strong></summary>

**Changes save immediately, not behind a Save button.** A permission screen with unsaved state is
one where somebody flips a switch, walks away, and believes a capability is off when it is still
on.

**Updates are optimistic but reverted from the server's response**, never assumed. The server may
reject what was asked for, and a screen claiming a capability is disabled while it still runs is
the worst outcome available.

</details>

`fetch_page` is the one that reaches the internet, and it is defended in three layers — see
[Security](./security.md).
