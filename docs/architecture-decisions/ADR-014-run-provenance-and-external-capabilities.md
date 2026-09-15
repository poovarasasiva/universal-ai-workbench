# ADR-014: Run provenance by instruction hash, and external tools inside the capability gate

Status: Accepted · Date: 2026-09-15

## Problem

Two questions the platform could not answer, both asked after the fact and both about trust.

1. **"Which prompt produced this answer?"** A run recorded which workflow ran. It did not record
   which agent, which version of that agent's instructions, which model, or which index generation.
   Agent definitions are configuration, so the text can change without a deployment - which meant an
   answer that was correct last month could not be explained today.

2. **"Who authorized this external tool call?"** Nobody, was the honest answer. External MCP tools
   were handed to agents as raw model functions, so a model could call one without passing through
   `CapabilityInvoker`: no permission check, no tenant policy, no approval gate, no audit entry.

The second was the more serious, and it had gone unnoticed because the code was *also* dead - the
registry that built those functions had no caller at all. A hole nobody had walked through yet.

## Decision 1: provenance is a hash of the rendered instructions

A run records the agents that ran, and for each a SHA-256 of the **fully rendered** instructions -
the exact text the model received, including the untrusted-content rule the platform appends.

### Why a hash rather than a version

A version is written by hand. Editing an agent's instructions in configuration does not move it, and
the edits that cause surprising answers are precisely the ones nobody thought worth a version bump.
`data v1` is therefore close to useless on its own; the hash changes whenever the text does.

Both are recorded. The version says what somebody intended; the hash says what actually ran.

### Why the *rendered* text

Hashing the definition's raw instructions would leave the appended safety rule outside the record,
so a change to that rule would be invisible in every run's provenance - which is exactly the change
most worth noticing.

This forced a second change worth having on its own: there had been **two** renderings of an agent's
instructions. Tool-using agents got the rule appended by the factory; structured single-shot calls
used a prompt constant with the rule already baked in. A hash is only meaningful if everything
hashes the same thing that was sent, so the two were collapsed into one function, and
`AgentPrompts` was deleted.

### Why it is collected ambiently

The agent factory is a singleton - clients are cached per model and shared by every caller - so it
cannot take a per-run dependency without that dependency becoming captive. The alternative is asking
every workflow to report its own provenance, and a workflow that forgets produces a run whose
provenance is quietly *incomplete*, which is worse than none: an empty field reads as "not
recorded", a half-filled one reads as "this is all that ran".

So it rides the asynchronous flow, like the tenant already does, for the same reason and with the
same discomfort. It is written from the two places that already know the answer - the agent factory
and the prompt resolver - and a workflow cannot use a prompt without the run noticing.

### Identifiers only

Provenance holds names, versions, hashes and model ids. Never prompts, arguments or results. Those
live in the opt-in, self-expiring trace store, which is what lets provenance be kept for the life of
the run record without becoming a second payload store.

## Decision 2: an external MCP tool is an ordinary capability

`ExternalMcpCapability : ICapability`, created per allow-listed tool at startup, resolved through
the same registry and invoked through the same `CapabilityInvoker` as `cancel_order`.

### Defaults are the strictest available

`HighRiskWrite`, requiring `admin.manage`, unless an operator lowers either per tool.

The platform cannot see what an external tool does. The only safe assumption about an unknown action
is that it changes something and that not everyone should be able to trigger it. The opposite
default would mean a server that later added a `delete_everything` tool got it admitted at whatever
the blanket setting was.

### Arguments are validated against the server's schema

Every first-party capability has a typed argument class, so the base class validates for it. An
external tool has no type: its shape is whatever a remote server declares at runtime. The server's
published JSON Schema is therefore the only contract available, and it is enforced before the call
leaves the process - so a malformed call fails locally with a message naming what was wrong, and a
call missing a field never reaches a server that might default it to something nobody intended.

A schema that will not compile does not block the tool. It was reviewed and allow-listed by an
operator, and letting a remote party disable an approved capability by publishing bad JSON is the
wrong failure direction. The tool runs unvalidated and the fact is logged.

We took a dependency (`JsonSchema.Net`) rather than writing this. A partial JSON Schema
implementation silently accepts what it does not understand, which is the wrong direction for a
trust boundary.

### The registry composes sources

`CapabilityRegistry` was built directly from DI, which made the surface fixed at startup - correct -
but also meant external tools could not be capabilities at all, because connecting to a server is
asynchronous and can fail. It now composes `ICapabilitySource` implementations: the static DI
source, and the MCP source that connects at startup.

The property that mattered is unchanged. The surface is still decided by configuration an operator
wrote and connections the platform chose to make, never by a model, a request, or a remote party's
suggestion.

## Consequences

- Every external tool call now appears in the audit trail with its risk, like any other capability.
- A config edit to an agent's instructions is visible in the next run's provenance without anyone
  remembering to bump a version.
- Two ambient values now exist (tenant, provenance) plus a third for the run token ledger. That is a
  pattern worth watching: each is justified by the same singleton-pipeline constraint, but a fourth
  should prompt a harder look at whether the pipeline should be scoped instead.
- `AgentPrompts` is gone, so there is one place an agent's instructions live.
