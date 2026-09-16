# ADR-015: Policy rules that only tighten, bounded delegation, and interop without a peer

Status: Accepted · Date: 2026-09-16

## Problem

Three questions arriving together, each about something the platform could express but not bound.

1. **"Refunds over £5,000 need two managers."** The capability policy could turn a tool off or
   restrict it to roles. It could not say anything conditional, and it could not ask for more than
   one approver — so a rule of that shape lived in a runbook and was enforced by whoever remembered
   it.

2. **"Let the manager agent hand the lookup to the data agent."** Nothing stopped an agent from
   being given every tool in the platform, because there was no way to compose agents at all.

3. **"Another system wants to call our agents."** No surface existed, and the .NET ecosystem offers
   no A2A SDK to build one against.

## Decision 1: a policy rule can only make the outcome stricter

Rules evaluate **after** `CapabilityAuthorizer`, and the combination takes the stricter of the two.
There is no code path by which a rule turns a refusal into a permission or removes an approval the
risk level already imposed.

### Why monotonicity is the whole design

Policy is configuration, and configuration is what somebody edits when a call keeps being refused.
A rule engine able to lower the floor would be a floor with an override written next to it —
reachable by exactly the person most motivated to get past the gate. Making the direction
structural means the question "could a policy grant something?" is answered by the type signature
rather than by reading every rule.

It is enforced twice: the **strictest** matching effect wins rather than the first, so rule order
cannot change meaning; and `Apply` takes the stricter of the authorizer's outcome and the rules'.
A property test drives 2,000 random rule sets at random calls and asserts the result is never
looser. Mutating `||` to `&&` in `Apply` fails two tests, so it is a test that can fail.

### Consequences

- `PolicyEffect` is ordered by strictness and that order is load-bearing; a test asserts it.
- An unknown field never matches, so a typo makes a rule inert rather than universal.
- `Allow` means "this rule has no objection", never "permit immediately".
- There is no timeout action that approves. A timeout is the absence of a decision, and treating
  silence as consent would make an unattended queue a rubber stamp.

## Decision 2: an edit to a pending approval discards the approvals already given

An approver may correct the arguments. Doing so records the correction and returns — it does not
approve. The terms are recomputed against the new arguments, and every vote cast so far is deleted.

### Why

An approver who could edit and approve in one action could raise an amount past the rule that gated
it and authorise it in the same click. And consent was given to *particular* arguments: keeping the
votes would let one approver change the amount after another had agreed to the original, which is
the exact substitution the argument hash exists to prevent — worse coming from inside the approval
screen than from a model.

### Consequence worth stating

The capability layer substitutes the edited arguments before anything reads them. A workflow re-runs
from the top after an approval, so the model proposes its originals again; without the substitution
the approver would watch the screen accept their correction and then see the original action run.

## Decision 3: delegation is bounded by an allow-list and by depth

An agent may hand work only to agents its own definition names, at most two levels deep, sharing the
parent's budget and running as the same caller.

### Why both bounds

The allow-list is the security bound. Delegation reaches tools the delegating agent was not given,
so an agent restricted to reading orders that could delegate to one which cancels them can cancel
orders through one level of indirection — with its own capability list still looking intact.

Depth is the resource bound, and it is deliberately dumber than cycle detection. Each level
multiplies the model calls one request can make; a cycle would do so without limit. Counting needs
no graph analysis and no agent to behave well.

The shared budget falls out of the token ledger being ambient to the run rather than being enforced
separately — which is why delegation cannot be used to buy a second allowance.

## Decision 4: A2A is implemented to the published shape and reported as unverified

There is no A2A package on nuget.org. The agent card and task endpoints are written to the published
contract, go through the same authentication, permission check and queue as every other entrance,
and expose only agents that opt in.

### Why it is recorded as unproven

It has not been exercised against a real A2A client, because no reference peer is available here.
The authorization is tested — anonymous send is refused, a token works, a non-exposed agent returns
not-found rather than forbidden. The interoperability is not. Calling it "A2A support" without that
qualification would be claiming evidence that does not exist, and the class summary says so in the
code rather than only here.

## What running it changed

Several decisions above are the second version, not the first.

- **Reasoning effort had to become opt-in.** Every other model capability treats unknown as "try
  it", because being wrong costs a round trip. Ollama answers a thinking request to a model that
  cannot think with an error — every chat call 500s. Guessing wrong there is an outage, so reasoning
  is the one capability that must be described before it is used.
- **No Ollama model could be priced.** A colon is the .NET configuration path separator and every
  Ollama tag contains one, so `"qwen2.5:1.5b"` as a key bound as a section `qwen2.5` containing
  `1.5b`. Every priced call silently cost zero. Pricing and model capabilities now bind from lists
  with the id as a value.
- **An unreachable MCP server stopped the API from starting**, under a comment promising it could
  not. The catch excluded `OperationCanceledException`, which is precisely what a per-server timeout
  throws.

Each was found by running the thing, not by reading it, which is the pattern worth carrying forward:
these are all cases where the code and the comment agreed with each other and both were wrong.
