# AI Workbench: Implementation Brief (for Claude Code CLI)

**Read first, in this order:**
1. This brief (the rules and the stage list).
2. `docs/ai-platform-evolution-plan.md` (the design: sections 0.1, B, E1–E10, F, G, I).
3. `PROGRESS.md` "Known gaps" and the ADRs in `docs/architecture-decisions/`.

**Mandate:** implement the whole plan below, stage by stage, without asking to continue between
stages. Stop only when every stage is done (or explicitly deferred with a written reason) and the
final checks in section 5 pass. Ask the user **only** for decisions that are genuinely theirs:
something that breaks a constraint in section 1, needs money or credentials, or deletes user data.

---

## 1. Non-negotiable rules

**Constraints the user set earlier (binding):**
- The platform has four goals: capability showcase, real low-cost product, reusable platform, learning vehicle.
- It must stay **laptop-runnable and free**: 8 GB RAM, Ollama `qwen2.5:1.5b`, Docker Compose (PostgreSQL, Redis, Qdrant). Anything needing a hosted model or paid service is **optional configuration**, never required, and the local path must keep working and passing.
- **No over-engineering, no AI hype.** No microservices, Kafka, Kubernetes, second database, knowledge graph, marketplace, browser/computer use, agent swarms, or local cross-encoder model.
- **An LLM judge never gates CI.** The CI gate stays deterministic; judge scores are advisory.
- **Chat history is never summarised.** Keep whole, contiguous recent turns (Phase 1a decision).
- **The audit trail stores no payloads.** Payloads live only in the opt-in, self-expiring trace store.
- **Governing principle:** the AI decides *what*, the application decides *whether*, deterministic code decides *how*. Authorization, tenancy, policy, budgets, state transitions and idempotency never depend on a model.

**Engineering rules:**
- **Extend, don't rebuild.** `CapabilityInvoker`, `CapabilityAuthorizer`, approvals, tenant filters, audit, the durable queue, `StructuredOutputService` and the trace store are the spine. New features go through them.
- **Developer-friendly means:**
  - one obvious extension point per concept;
  - config over code where it's already the pattern (`AgentDefinition`);
  - clear error messages that name the key/value;
  - no new abstraction without a second implementation or a test double that needs it.
- **No dead code or dead flags.** Every option added is read and tested. Every interface has a caller. This was the Phase 0 defect class; don't reintroduce it.
- **Descriptive property names**; minimal-but-hardened code; `CancellationToken` everywhere; `Result`/`Error` for expected failures; options with `ValidateOnStart`.
- **Tenant context everywhere.** Every new table has `TenantId` with the EF global filter; every new query is tenant-scoped; every new vector query keeps tenant + ACL filters *inside* the store query.
- **Migrations:** one per stage, named for the feature, generated after a build (not `--no-build`). Existing rows must keep working (defaults, backfill where needed).
- **Nothing is marked done until it compiles, tests pass, and it has been exercised at runtime** (existing PROGRESS.md rule). Live-verify each stage against the running stack (`./scripts/start.ps1`, `./scripts/demo.ps1`).

---

## 2. Working loop per stage

1. Inspect the code involved (don't trust the plan's file references blindly; verify them).
2. Implement the minimum design in section 3.
3. Unit tests for the deterministic logic, and contract/pipeline evals where a model is involved.
4. Run `./scripts/verify.ps1` (build, backend + frontend tests, evals, mutation check). Fix until green.
5. Live check the stage's **acceptance** criteria against the running stack. Record the evidence.
6. Update docs:
   - `PROGRESS.md`: stage section with evidence;
   - the relevant `docs/*.md` page;
   - `README.md` tables if counts or features changed;
   - an ADR when a real trade-off was made;
   - the docs site (`website/`) pages that describe the changed feature. Build it to check.
7. Commit (conventional message, one commit per stage or per coherent sub-step) and push. Check that CI passes; fix it if not.
8. Continue to the next stage without asking.

If memory is low (under ~1.5 GB free), stop the stack before running tests, as the existing memory guard advises.

---

## 3. Stages

Each stage lists **Build** (minimum design), **Not in scope**, and **Acceptance**.
Design details: see the matching section of `docs/ai-platform-evolution-plan.md`.

### Stage 1 — Quick wins, provenance, MCP through the gate
**Build:**
- **External MCP tools become capabilities** (plan E5). Add `ExternalMcpCapability : ICapability` created from allow-listed MCP tools.
  - Risk defaults to `HighRiskWrite` and the permission defaults to `admin.manage`, both overridable per tool in `Mcp:Servers[].Tools`.
  - Arguments are validated against the server's JSON schema before the call. Results stay fenced as untrusted data.
  - Make `CapabilityRegistry` accept a refreshable source so these register after async connect.
  - Remove the raw `AIFunction` path so nothing can bypass `CapabilityInvoker`.
- **Run provenance** (plan E4): on `WorkflowExecution`, record the agent name and version, a SHA-256 of the rendered instructions, the model id per role used, and the embedding version. Serve it at `GET /api/workflows/{id}` → `provenance`.
- **Single prompt source:** move the Analysis, Validation, ResearchPlanner, SourceReader and ResearchSynthesiser prompts from `AgentPrompts` into `BuiltInAgents` definitions. Workflows resolve them via `AgentRegistry`. Delete `AgentPrompts` and `CreateDataAgent`.
- **Enforce `ModelCapabilities.ToolCalling == false`** in `WorkbenchAgents.CreateFrom` (refuse tools with a clear error).
- **Handle `DbUpdateConcurrencyException`:** return 409 ProblemDetails via the exception-handler pattern already used for quotas.
- **Remove the unused `Microsoft.Agents.AI.Workflows` package pin.**
- **Persist tokens per step:** record input and output tokens on `WorkflowStep` alongside the existing run totals.

**Not in scope:** MCP OAuth, Tasks, a UI for MCP servers.
**Acceptance:**
- An MCP tool call appears in audit and trace with its risk, and is refused for a Viewer.
- `grep` finds no `AgentPrompts`.
- A run's provenance shows the agent version and prompt hash.
- Editing an agent's instructions in config changes the hash on the next run.

### Stage 2 — Core vs modules (plan E1)
**Build:**
- **`IWorkbenchModule`** (services, EF model configuration, permissions, agent definitions, seed).
- **Move Commerce and Operations out of core.** Orders/customers go to `Modules/Commerce` and incidents to `Modules/Operations`, as folders or projects. Choose the smaller change that still gives an architecture test a boundary to enforce. Research/code stay core capabilities behind their existing permissions.
- **`PermissionRegistry`** replaces domain permission constants. Core keeps platform permissions; modules contribute theirs. Unknown permission on a capability → startup failure naming it.
- **`IntentCatalog`** built from registered workflow definitions (name, description, examples) replaces the `RequestIntent` enum in `IntentRouter`.
- **Move ports** `ITenantProvider` and `IDocumentStorage` to Application.
- **`GoalWorkflow`** takes its step agent and capability set from an agent definition (config), not hard-coded order capabilities.
- **Architecture test:** core assemblies/namespaces never reference a module.
- **Add a tiny third sample module** (e.g. `HrPolicy`: one read capability plus one agent definition) to prove a module needs zero core edits.

**Not in scope:** plugin loading from DLLs at runtime, NuGet packaging.
**Acceptance:**
- All existing tests and evals pass.
- The sample module works end to end with zero core file changes (show the diff).
- The EF migration keeps existing data (table names unchanged, or migrated).

### Stage 3 — Run journal, checkpoint/resume, run stream (plan E2)
**Build:**
- **`RunEvents` table** (tenant, run, sequence unique, type, metadata JSON, trace reference). **No payloads**; they stay in the trace store.
- **Record events through `WorkflowContext`** so existing workflows emit them unchanged. `WorkflowStep` stays as today (don't rewrite it into a projection unless trivial).
- **`RunCheckpoints`:** `PlanExecutor` saves the plan and step results after each completed step and before an approval suspend. On reclaim or resume it loads the checkpoint and skips succeeded steps.
- **`GET /api/workflows/{id}/stream` (SSE):** replays events after `Last-Event-ID`, then tails new ones (a short DB poll is fine; no broker). Wire the frontend run detail view to it, with polling as fallback.
- **`POST /api/workflows/{id}/pause|resume`**, and cancel as today.

**Not in scope:** re-run replay with recorded tool results (Stage 6 uses the journal read-only), event sourcing of every table.
**Acceptance:**
- Kill the API mid-`goal` run → on restart it resumes and **does not repeat completed steps**. Prove it by model-call count in the trace or logs.
- An approval resume continues from the checkpoint.
- The browser run view updates live without polling.

### Stage 4 — Generic agent runtime (plan E3)
**Build:**
- **Extend `AgentDefinition`** with only fields that get used now:
  - `Mode` (SingleTurn | ToolLoop | PlanAndExecute)
  - `Budget` (MaxSteps, MaxToolCalls, MaxTokens, MaxCost, MaxDuration; only tightens)
  - `KnowledgeScopes`
  - `Memory` (policy for Stage 5)
  - `OutputSchema` (registered name)
  - `Evaluators` (names)
  - `SubAgents` (allow-list, Stage 9)
- **`AgentRuntime.RunAsync(definition, goal, caller)`** on the existing engine and queue:
  - context build → plan (if mode) → act → **evaluate** → replan / interrupt / stop;
  - evaluators run deterministic checks first (schema, citations, required facts), then an optional critic through the `validation` agent;
  - failure → bounded replan → otherwise answer with explicit "not established".
- **Interrupts** (`NeedsApproval`, `NeedsClarification`, `BudgetExhausted`) suspend the run through the journal.
- **Budget guard** enforces tokens and cost per run (extend the quota middleware to read the run's budget from the ambient context).
- **`POST /api/agents/{name}/runs`.** Re-express `goal` and `order-status` as definitions. Keep coded workflows (incident, deep-research) calling the runtime for sub-steps only where it removes code.

**Not in scope:** a visual agent designer, dynamic agent creation via API.
**Acceptance:**
- A new agent defined **only in config** runs plan → act → evaluate.
- A deliberately wrong step result triggers replan (scripted fake model in unit tests; one live example).
- A run over its token budget stops with `BudgetExhausted` and a partial answer.

### Stage 5 — Retrieval v2, async ingestion, context builder, memory (plan E9, E10)
**Build:**
- **True hybrid retrieval:** PostgreSQL full-text (`tsvector` + GIN on chunk rows) produces lexical candidates **with the same tenant / version / embedding / ACL filters in SQL**. Fuse with the vector candidates via RRF in `Retriever`. The Azure AI Search adapter may use its native hybrid.
- **`IReranker` port** with a no-op default and an Azure semantic ranker adapter (config-selected). **No local cross-encoder.**
- **Query rewriting** via the Fast role, max 3 queries, behind `Rag:QueryRewrite` (default off). Measure with the retrieval eval before recommending on.
- **Async ingestion:** upload returns 202 with a document id; a `document-ingest` job runs on the durable queue. The UI shows an "indexing" status. **Re-index job** per embedding version.
- **`ITokenCounter`** (approximate, per model family) replaces character budgets in compaction, retrieval packing and tool-result bounding. Keep whole contiguous turns; **no summarisation**.
- **`ContextBuilder`:** one place assembles messages with trust tiers, per-section token budgets from `ModelCapabilities.ContextTokens`, stable-prefix ordering (prompt-cache friendly) and a provenance map.
- **`IMemoryStore`:**
  - scopes: Conversation, User, Agent, Tenant; kinds: Fact, Preference, Episode;
  - stored in Postgres, with vectors in the existing store under a `memory` collection;
  - **writes only through capabilities** (`remember`, `forget`: LowRiskWrite, audited, policy-controlled);
  - episodic memories derived from completed runs (goal, outcome, failure reason);
  - user-visible list and delete endpoints plus a small UI panel; retention per scope; never cross-user recall.

**Not in scope:** knowledge graph, HyDE, contextual chunk enrichment, OCR, summarised memory.
**Acceptance:**
- A keyword-heavy retrieval eval set shows improved recall over the current baseline (add the cases).
- An ACL-restricted document is still invisible to a lower role via the lexical path.
- Upload of a large PDF returns immediately and the document becomes searchable.
- A user fact remembered in one conversation is recalled in another for the same user, and **not** for another user.

### Stage 6 — Evaluation platform (plan E8)
**Build:**
- **Store datasets, runs and results** in Postgres (import the existing JSONL; keep the JSONL as the source in Git).
- **`EvalRunner`** executes cases against an agent@version / prompt hash / model / retrieval config and stores scores.
- **`GET /api/evals/compare?a=&b=`.**
- **Evaluators behind `IEvaluator`:**
  - existing deterministic scorer;
  - schema and citation validity;
  - retrieval recall@k / MRR;
  - **advisory LLM judge** using `Microsoft.Extensions.AI.Evaluation` if it fits, else a small rubric judge. It runs only when a judge model role is configured and is **never** part of pass/fail.
- **`POST /api/workflows/{id}/feedback`** (rating + reason) with a thumbs control in chat and run views. Admin can promote feedback into a dataset case (reviewed, with rationale required, as today).
- **Inspect replay:** a run detail page shows journal events with their trace payloads where not expired.
- **CI:**
  - PR: unchanged (hygiene + contracts);
  - nightly scheduled workflow: pipeline evals on the local model in a container;
  - release: deterministic baseline compare that fails on regression.

**Not in scope:** A/B traffic splitting, online judging of production traffic.
**Acceptance:**
- Changing an agent prompt produces a stored eval run and a compare report showing the diff.
- Lowering a threshold in the baseline still turns CI red.
- Judge scores appear in the report only.

### Stage 7 — Governance: policy v2, human interaction v2, PII (plan E6, E7)
**Build:**
- **Policy rules** per tenant and capability:
  - typed JSON conditions over `argument.*`, `caller.role`, `caller.permission`, `time`, `data.classification`;
  - effects: Allow | Deny | RequireApproval(levels, approverRole, timeoutAction) | Escalate(role);
  - evaluated after `CapabilityAuthorizer`, and **monotonic**: a rule can only make the outcome stricter. Add a property test that random rules never loosen the floor;
  - compiled and validated on save; versioned; the version is recorded in provenance;
  - minimal admin UI (list, add, disable) on the Capabilities page.
- **Human interaction v2**, all via journal interrupts and the existing approvals store:
  - approve-with-edits (new args hash; policy re-check);
  - clarification request to the requester (run suspends; answer resumes);
  - escalation to a role;
  - multi-level approval with distinct approvers;
  - timeout action (reject | escalate | cancel; **never auto-approve**);
  - delegation to a named user holding the same grant (audited);
  - approvals page: inbox tabs for these.
- **`INotificationSender` port:** no-op default plus a generic webhook adapter.
- **`IPiiDetector` port:** regex baseline for email, phone, card-like numbers and IDs (configurable patterns). Applied to trace payloads, memory writes, and prompts sent to non-local providers (redact or refuse per config). Optional Azure AI Language adapter.

**Not in scope:** Cedar/OPA, a rule scripting language, classifier-based injection detection (leave a port only if a caller exists), Entra ID/MSAL (needs a tenant; keep documented as the pre-real-users step).
**Acceptance:**
- "Refund over threshold needs 2 approvers" works live.
- An approver edits the amount and the edited call executes once.
- An agent clarification round-trip resumes the run.
- PII is masked in a stored trace.
- The monotonicity property test passes.

### Stage 8 — Models: selection policy, per-tenant provider, reasoning controls, caching
**Build:**
- **`IModelSelectionPolicy`:** candidates per role with capability requirements (tool calling, structured output, vision, context size) and optional cost/latency preference. Configured, not learned.
- **Per-tenant provider/model override** (`Tenants:{id}:AI`), resolved through `ModelRouter` with the ambient tenant.
- **Reasoning controls per role** (effort / thinking budget) passed via `ChatOptions` where the provider supports it; ignored with a log line otherwise.
- **Embedding cache** (content hash + embedding version, Redis). **No response cache.**
- **Cost budgets per tenant/agent/user** surfaced in the UI (existing pricing options), extending the Stage 4 budget guard.

**Not in scope:** learned routing, semantic response cache.
**Acceptance:**
- Tenant B uses a different model than tenant A in the same process.
- A role requiring tool calling never selects a non-tool model.
- A repeated ingest hits the embedding cache (metric).

### Stage 9 — Scheduling, delegation, interop
**Build:**
- **Scheduler:**
  - `Schedules` table (tenant, cron, agent or workflow, input, service identity with explicit roles) feeding the existing durable queue;
  - covers re-index, nightly evals and scheduled agents;
  - closes the "unmetered background calls" residual risk (runs carry a tenant).
- **Bounded sub-agent delegation** in `AgentRuntime` via the `SubAgents` allow-list:
  - isolated context, same caller, shared budget, max depth 2;
  - internal `AgentTask` / `AgentResult` records with correlation, parent run id and tenant.
- **A2A:** expose opted-in agent definitions as A2A agents (agent card + task endpoints) through the same auth, policy and invoker. Consume an external A2A agent as a capability (same shape as MCP external capabilities).
- **MCP SDK upgrade** to the version supporting the 2026-07-28 spec. Map MCP **Tasks** for long-running external tools to journal interrupts. Verify OAuth support for external servers (config-driven credentials only).

**Not in scope:** agent marketplace, group-chat orchestration, browser use, voice, knowledge graphs.
**Acceptance:**
- A nightly schedule runs a re-index and an eval run.
- A manager agent delegates to a sub-agent and the trace shows parent/child runs.
- An external A2A client can call an exposed agent with a token and is refused without one.

---

## 4. Explicitly deferred (write the reason in PROGRESS.md, don't build)

- Tool search / progressive disclosure: only needed past ~100 capabilities.
- Semantic response cache.
- Structure-aware or multimodal ingestion.
- OCR.
- Speech.
- Browser/computer use.
- Knowledge graph.
- Fine-tuning.
- Public NuGet SDK packages.
- Agent marketplace UI.
- Entra ID + MSAL: needs an Azure tenant; it remains the documented first step before real users.
- Azure profile live verification: needs a subscription.

---

## 5. Final checks before stopping

- [ ] `./scripts/verify.ps1` green. Record the backend, frontend, eval and mutation counts.
- [ ] CI green on the last push (build, tests, contract evals, CodeQL, SBOM, container smoke).
- [ ] `./scripts/demo.ps1 -Demo All` passes.
- [ ] Every stage's acceptance evidence recorded in `PROGRESS.md`.
- [ ] `README.md` status table, capability/permission/workflow counts and architecture diagram updated to the live registry (check against `/api/capabilities`, `/api/workflows/definitions`, `/api/agents`).
- [ ] Docs updated:
  - `docs/threat-model.md`: new residual risks for policy v2, memory, A2A and the scheduler;
  - `docs/evaluation.md`, `docs/workflows.md`, `docs/human-in-the-loop.md`, `docs/mcp.md`;
  - new `docs/memory.md` and `docs/modules.md`;
  - new ADRs for modules, the run journal, policy monotonicity and A2A;
  - website pages rebuilt.
- [ ] `docs/ai-platform-evolution-plan.md` status line set to "Implemented", with a short "what shipped vs deferred" table at the top.
- [ ] Grep check: no option class property unread, no interface without a caller, no `TODO` left from this work.
- [ ] Final message to the user in **short highlights** (the user prefers point form): what shipped per stage, live proof, what was deferred and why, anything needing their action.
