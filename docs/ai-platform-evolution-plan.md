# AI Workbench: Platform Evolution Plan (assessment first, no code changed)

Date: 2026-09-15 · Scope: `src/`, `tests/`, `docs/`, `PROGRESS.md`, `README.md`, CI, **prior Claude CLI sessions** · Status: **Implemented** (stages 1-9 built and accepted; see `PROGRESS.md` for the evidence per
stage, and `docs/architecture-decisions/ADR-015` for the decisions the last three stages turned on).
Two things in it were deferred on evidence rather than built: the MCP SDK upgrade, because 2.2.0 is
already the latest and already declares the 2026-07-28 revision, and MCP Tasks, because no such API
exists in the published packages. A2A is built but its interoperability is unverified - there is no
.NET SDK and no reference peer was available.

## What shipped, and what did not

| Stage | Shipped | Not shipped, and why |
|---|---|---|
| 1 · Quick wins, provenance, MCP through the gate | Run provenance on every external call; MCP servers invoked through the same capability gate | Two items were already true in the code and needed no work |
| 2 · Core vs modules | Module boundary, enforced by `LayeringTests`, demonstrated by a real HR-policy module | Extracting the order/customer domain into a module - the boundary is proven by a smaller one |
| 3 · Run journal, checkpoint/resume | Durable queue (`FOR UPDATE SKIP LOCKED`), step journal, resume rather than re-run, run stream | — |
| 4 · Generic agent runtime | Agents as data: identity, instructions, model role, tool allow-list, budget, version | `KnowledgeScopes`, `Memory`, `OutputSchema`, `SubAgents` deferred to the stages that consume them, rather than shipped as dead flags |
| 5 · Memory and retrieval v2 | Server-side conversation memory, async ingestion, context builder, token counter, hybrid retrieval with RRF | Summarisation of history - the brief forbids it; recent turns are kept whole |
| 6 · Evaluation platform | Dataset-driven evals, deterministic scoring, `EvalRunner`, CI regression gate | LLM-as-judge as a gate. Judge output is advisory and never fails CI |
| 7 · Policy depth, human interaction | Conditional policy rules with monotonic strictness, approval revision, escalation, delegation, separation of duty, `ask_user`, deadlines on both kinds of waiting | — |
| 8 · Models | Model capability registry, opt-in reasoning effort, embedding cache, pricing, cost budgets, usage screen | A local cross-encoder re-ranker: it needs a model the laptop budget cannot hold |
| 9 · Scheduling, delegation, interop | Cron schedules running as a named service identity, sub-agent delegation with its own allow-list and depth limit, A2A endpoints | MCP SDK upgrade (2.2.0 is current and already declares the 2026-07-28 revision) and MCP Tasks (no such API exists in the published packages) |

**Unverified rather than deferred:** A2A is built and tested locally - anonymous send refused, token
accepted, non-exposed agents hidden - but the wire format has never met a real peer. There is no
.NET A2A SDK and no reference implementation was available to test against.

**Measured limitation of the free model.** `qwen2.5:1.5b` is a capable tool caller and an unreliable
judge of when to stop. It invented an order code rather than calling `ask_user`, reported an
unrelated order's history with confidence, and called `delegate_to_agent` with both required fields
empty. None of these produced an error; all produced fluent, wrong answers. The mechanisms are
tested; whether a small model reaches for them is a property of the model, and it is why the
deterministic gates exist.

> **Bottom line.** Earlier phases built a governance kernel that is better than most platforms have:
> capability invoker, argument-bound approvals, tenant isolation, append-only audit, write
> idempotency, SSRF boundary, quotas, traces. The next step is not more hardening of that kernel.
> It is **making the platform generic and resumable**: pull the order/customer/incident domain out
> of the core, turn agents and workflows into data that runs on one runtime, and make execution a
> persisted journal that can pause, resume, replay and be evaluated.
>
> Today the platform is at **Stage 4 (agentic AI with strong governance)**. Built right, the plan
> below reaches **Stage 6 (AI execution platform)** in about 6 phases, without microservices,
> Kafka, Kubernetes or a second database.

---

## 0. How this was assessed

- Read: README, PROGRESS (all phase sections plus roadmap phase 6), all ADRs, threat model, evaluation doc, and ~95 source files across Domain, Application, AI, Infrastructure and Api, plus eval scorer and datasets.
- Checked every claim below against code with grep, not against the docs.
- **Not read in full:** `DeepResearchWorkflow`, `IncidentInvestigationWorkflow`, the Angular frontend, most unit tests, EF migrations. Findings about those are marked *(docs only)*.
- **Prior Claude CLI sessions read** (`docs/sessions/*.jsonl`): the original 100-section build brief, the 2026-09-14 capability assessment (`cozy-churning-simon` plan), your answers to its scoping questions, and the Phase 0–6 implementation log. See **section 0.1**.
- **New technology checked on the web** (Sept 2026): MCP spec 2026-07-28 (stateless core, OAuth/OIDC, Tasks, Apps), Microsoft Agent Framework workflow checkpoints and the Durable Task extension, and A2A under the Linux Foundation.

---

## 0.1 Reconciliation with prior CLI sessions

### Constraints you set earlier (still binding on this plan)

| Decision | Source | Effect on this plan |
|---|---|---|
| Goal is **all four**: capability showcase, real low-cost product, reusable platform, learning vehicle | Your answer, 2026-09-14 assessment | Genericity (E1, E3) and provenance (E4) rank higher than frontier features |
| **Laptop-runnable and free now**; cloud later; plug-and-play across environments | Same | Anything needing a hosted model or paid service is **cloud-optional**, never required |
| **Do not chase AI hype · do not over-engineer** (§67, §76) | Brief + docs review | Every P2/P3 item stays gated on a measured need |
| Not recommended: microservices, Kafka, K8s, second DB, knowledge graph, marketplace, **LLM-as-judge in the eval gate**, **cross-encoder re-ranking on the laptop**, **browser/computer use**, swarms | Prior plan §F | Adopted here unchanged (see adjustments below) |
| Conversation compaction keeps **whole, contiguous recent turns, no summarisation** ("lossy in a way a user can predict") | Phase 1a | Context builder no longer proposes summarising history |
| Audit stores **no payloads, permanent**; trace stores **payloads, opt-in, self-expiring** | Phase 1b | Run journal keeps metadata + references only; payloads stay in the expiring trace store |
| Step checkpointing deferred: **a cost problem, not a safety one** (write idempotency covers duplicate effects) | Phase 5/6 notes | Checkpointing lowered from P0 to **P1**, justified by cost of the new planner loop, not safety |
| Wired-but-dead code is a defect class to hunt (Phase 0) | Phase 0 | MCP client finding (E5) is the same class, still present |

### Where this plan changed because of those sessions

| Item | Rev 1 said | Rev 2 says | Why |
|---|---|---|---|
| Execution journal / checkpoints | P0; journal as payload source of truth | **P1**; journal = metadata + refs; payloads remain in expiring trace store | Keeps the audit-vs-trace retention trade-off you already made; checkpointing was explicitly judged cost-only |
| LLM-as-judge | Part of nightly/release gate | **Advisory only, never a gate**; runs only when a cloud-optional judge model is configured | Prior decision: deterministic gate, no LLM judge in CI |
| Reranker | P1, off by default | **Port only (P2)**; implementations cloud-optional (e.g. Azure semantic ranker). No local cross-encoder | 8 GB laptop can't hold one alongside the chat model |
| Context builder | "summarise old turns" | **No summarisation**; switch character budgets to token budgets, keep whole contiguous turns | Phase 1a decision |
| Browser / computer use | P3 prototype | **Reject (now)** | Prior §F |
| Hosted model for Reasoning/Judge | "Decision needed" | **Cloud-optional profile**, local path must keep working | Free-on-laptop constraint |

### Things prior sessions reported done that the code does not show

| Claim (from session recap) | What the code shows today | Action |
|---|---|---|
| "Phase 4 — **SSE for runs**" | Only `ChatEndpoints` emits `text/event-stream`; `WorkflowEndpoints` is poll-only | Keep run event stream as P1 |
| "Hybrid retrieval with RRF" (and docs corrected to say so) | True, but fusion runs over the **vector top-N only**; lexical never adds candidates | Keep E9 "true hybrid" (Postgres full-text, no new infra, laptop-safe) |
| Prior plan §D: `ITenantProvider` / `IDocumentStorage` are ports declared in Infrastructure | Still in Infrastructure | Carried into Phase 1 (E1 module split moves ports to Application) |
| Prior plan §D: one AI provider process-wide, no per-tenant provider | Still true | Added to Phase 4 model selection policy |
| Prior plan C#15: no `DbUpdateConcurrencyException` handling | Still none anywhere | Added as a quick win |
| Prior plan C#12/14: approval escalation/modification/delegation; prompt registry | Separation of duty was built; the rest was not | E7 and E4 carry them forward |

### Genuinely new in this plan (not raised in prior sessions)

Core de-domaining into modules (E1) · MCP client dead + would bypass the invoker (E5) · `GoalWorkflow` hard-codes the `data` agent and order capabilities · agent/prompt version not recorded on runs · duplicated prompts (`AgentPrompts` vs `BuiltInAgents`) · evaluate-before-replan in the loop · conditional policy rules · memory beyond conversations · MCP 2026-07-28 spec (Tasks, OAuth) · A2A · reasoning-effort controls · tool search for large capability sets.

---

## A. Current capability map (evidence-based)

Legend: ✅ Implemented · 🟡 Partial · ❌ Missing

### A.1 Agentic core loop

| Loop stage | State | What actually exists |
|---|---|---|
| Observe / understand | 🟡 | `IntentRouter`: fast model, escalates when unsure. **Intent enum is domain-specific** (`OrderStatus`, `IncidentInvestigation`…) |
| Plan | ✅ | `Planner` (structured `Plan` DAG), `PlanValidator` (cycles, self-deps, duplicates, max steps) |
| Act | ✅ | `PlanExecutor` runs ready steps with bounded parallelism; steps go to an agent through `ChatClientAgent` |
| Observe result | 🟡 | Step text is stored in memory. **No structured observation**, and the plan is never persisted |
| Evaluate | ❌ | No check that the goal was actually met. Replanning **only triggers when a step fails**, not when a step succeeds with the wrong answer |
| Replan | 🟡 | `ReplanAsync` with `MaxReplans`. Wholesale replacement, not persisted |
| Reflection / critic | 🟡 | `validation` agent exists, but only the incident workflow wires it in *(docs only)* |
| Failure recovery | 🟡 | Lease + heartbeat + reclaim. **Recovery re-runs from the top** (PROGRESS "Known gaps"); plan and step results are lost |
| Controlled autonomy | ✅ | Risk levels, approval gate, budgets (steps, tool calls, turns, timeout) |
| Human escalation | 🟡 | Approve/reject only, for a high-risk capability call |

**Verdict:** a real plan → act → replan-on-failure loop with excellent guardrails. It is not yet
observe → **evaluate** → replan, and it is not resumable.

### A.2 Platform capabilities

| Area | State | Evidence / gap |
|---|---|---|
| Model abstraction (M.E.AI `IChatClient`) | ✅ | `ChatClientFactory`, provider set only by config |
| Role-based routing (Fast/Chat/Reasoning/Vision) | ✅ | `ModelRouter` |
| Model capability registry | 🟡 | `ModelCapabilityRegistry` exists. Only `StructuredOutput` changes behaviour; `ToolCalling` is **displayed but never enforced** (used only in `AgentEndpoints`) |
| Cost/latency/context-aware routing | ❌ | Static role → model map |
| Fallback | ✅ | `FallbackChatClient`: marked as degraded, never used for high-risk calls |
| Structured output + repair | ✅ | `StructuredOutputService`: schema, DataAnnotations, one repair, prompt-JSON fallback |
| Capability registry | ✅ | `ICapability`, `CapabilityDescriptor` (schema, risk, permission, timeout, MCP flag). **No output schema, version, rate limit or retry policy per capability**; the registry is fixed at startup and holds DI types only |
| Capability authorization pipeline | ✅ | Global allow-list → workflow allow-list → permission → high-risk grant → approval |
| Capability policy (tenant admin) | 🟡 | Enable/disable and role-narrowing only. **No conditions** (argument values, amount thresholds, time, data classification) and no Allow/Deny/Ask decision |
| Approvals | ✅ | SHA-256 argument binding, single use, expiry, separation of duties, resume as the original requester |
| Human-in-the-loop beyond approve/reject | ❌ | No modify-and-approve, clarification request, escalation chain, multi-level approval or delegation |
| Write idempotency | ✅ | `ICapabilityIdempotencyStore` (run + capability + args hash) plus HTTP `Idempotency-Key` |
| Workflow engine | 🟡 | Plug-in `IWorkflow` **C# classes**; the engine owns limits and persistence. Workflows cannot be defined without a build |
| Agent definitions as config | 🟡 | `AgentDefinition` + `AgentRegistry` (config merged over built-ins). **Only `GoalWorkflow` uses it, and it hard-codes `"data"`**. The other workflows use `AgentPrompts` constants, so prompts live in two places |
| Agent/prompt version provenance | ❌ | `AgentDefinition.Version` exists but is **never recorded on `WorkflowExecution`**. Prompts in `AgentPrompts`/`SystemPrompts` carry no version |
| Durable queue | ✅ | Postgres lease queue, heartbeat, `StaleWorkflowReconciler`, capped concurrency |
| Checkpoint / resume / replay | ❌ | Nothing checkpointed. Approval resume also re-runs from the top |
| Streaming | 🟡 | Chat SSE with token and activity events (`ActivityRecorder`, in-memory, per request). **Workflows are poll-only**; no persisted event stream |
| Execution traces | ✅ | `ExecutionTraceEntry` (Capability/Model/Retrieval, input/output, retention) |
| OpenTelemetry | ✅ | `UseOpenTelemetry` on the pipeline, capability spans, metrics for tokens, cost and approvals |
| Cost | 🟡 | Cost **metrics** from `PricingOptions`; per-tenant **daily token** quota. No per-run, per-agent or per-user cost budget; tokens not persisted per step |
| Conversation memory | 🟡 | `Conversations` persisted; `ConversationCompactor` trims by **characters**, not tokens, and does not summarise |
| Long-term / episodic / semantic memory | ❌ | None |
| Context engineering | 🟡 | Bounded tool results (32 KiB), bounded RAG context, untrusted-data fencing. No token budgeter, ranking across sources, tool-result compaction or provenance-aware context builder |
| RAG ingestion | ✅ | Parsing (txt, md, csv, json, pdf, docx), boundary-aware chunking, versioning, supersession, duplicate detection, ACL (visibility + roles) pushed into the vector filter |
| RAG ingestion async | ❌ | `DocumentEndpoints` calls `IngestAsync` **inside the upload request** |
| Hybrid retrieval | 🟡 | **Lexical scoring only re-ranks the vector candidates** (`Retriever.Fuse`). A document with the exact keyword but low embedding similarity is never retrieved. Not true BM25/sparse hybrid |
| Re-ranking / query rewriting / multi-query | ❌ | `RerankingEnabled` was removed as dead config |
| Citations + provenance | ✅ | Document, version and excerpt; invented markers reported |
| MCP server | ✅ | Tools through the same `CapabilityInvoker`, permission-filtered listing |
| MCP client | ❌ **(dead code + latent bypass)** | `McpClientRegistry` is registered in `Program.cs` but **`GetToolsAsync` has no callers**. `SanitisedMcpTool` is a raw `AIFunction`; if wired as-is it would **skip `CapabilityInvoker`** (no risk, permission, policy, audit, trace or approval) |
| Guardrails | 🟡 | Input size check; output check for prompt leaks and malformed tool JSON; attachment byte checks; MCP description sanitiser. **No PII detection or redaction, no classifier-based injection detection, no per-capability output validation** |
| Code execution | ✅ | Docker sandbox, stdin-only, no network, read-only filesystem, limits verified against a real daemon; off by default |
| Web research | ✅ | 3-layer SSRF boundary, SearxNG/Brave ports |
| Evaluation | 🟡 | Three tiers, JSONL datasets, deterministic scorer, baseline file. **Pipeline evals are opt-in and not in CI; no LLM-as-judge, no stored eval runs, no version-to-version comparison, no production feedback capture** |
| Identity / RBAC / tenancy | ✅ | JWT everywhere, fallback-deny policy, tenant from claim, EF global filters, ambient tenant |
| Scheduling | ❌ | None (threat model already flags scheduled jobs as unmetered) |
| Multi-agent | 🟡 | Fixed sequential pipeline in the incident workflow; no generic delegation |
| A2A interop | ❌ | — |
| Browser / computer use | ❌ | — |
| Multimodal | 🟡 | Image input to the Vision role only |
| Speech | ❌ | — |
| CI/CD | ✅ | Build, 279 tests, contract evals, CodeQL, SBOM, container smoke test. No deploy stage (no target) |
| Unused dependency | ⚠️ | `Microsoft.Agents.AI.Workflows` is pinned in `Directory.Packages.props` and referenced by no project |

---

## B. What is actually blocking a *generic* platform

These are the real reasons the previous phases felt like "improving existing code only": the core
is shaped around one sample domain.

1. **The domain is inside the core.** `Domain/Entities/Business.cs` (Customer, Order, Incident), `Domain/Security/Permissions` (`order.read`, `customer.write`…), the `RequestIntent` enum, `OrderCapabilities` in `Application`, and `GoalWorkflow` hard-coding order and customer capabilities. A new use case (HR, legal, DevOps) means editing core projects.
2. **Workflows are code; agents are only half-data.** The runtime cannot run "agent X with capabilities Y under policy Z" without a new C# class.
3. **Execution is not a journal.** State is spread across `WorkflowStep` (display), `ExecutionTraceEntry` (debug, expiring), `ActivityRecorder` (in-memory) and `CapabilityExecution` (idempotency). None of them can resume or replay a run.
4. **No provenance of *what* produced a result.** Model id is traced, but agent version, prompt hash, policy version and tool-schema version are not.
5. **External tools are outside governance.** The MCP client is not wired, and the natural way to wire it bypasses the invoker.
6. **Evaluation is offline-only.** There is no feedback loop from production, so prompt, model or retrieval changes cannot be compared safely.

---

## C. Top 10 recommended enhancements (ranked)

Scoring = Value × Genericity × Production-readiness ÷ Complexity (1–5 each).

| # | Capability | Current | Value | Complexity | Priority | Recommendation |
|---|---|---|---|---|---|---|
| 1 | **Core de-domaining** (platform core vs pluggable "modules") | Domain in core | Very high | Medium | **P0** | Implement |
| 2 | **Execution journal + checkpoint/resume** (event-sourced run log) | Missing | High | High | **P1** | Implement (own it in Postgres); cost-driven, not safety-driven (see 0.1) |
| 3 | **Generic Agent Runtime** (definition-driven; plan → act → evaluate → replan; interrupts) | Partial | Very high | Medium-high | **P0** | Implement by generalising `GoalWorkflow` + `PlanExecutor` |
| 4 | **Unified provenance & versioning** (agent, prompt hash, model, tool schema, policy, index) | Missing | High | Low-medium | **P0** | Implement (quick win) |
| 5 | **MCP client through `CapabilityInvoker`** (external capability adapter) | Dead code | High | Low-medium | **P0** | Implement (quick win, security fix) |
| 6 | **Policy Engine v2** (conditional rules → Allow/Deny/RequireApproval/Escalate) | Partial | High | Medium | **P1** | Implement, still deny-by-construction |
| 7 | **Human Interaction v2** (approve-with-edits, clarify, escalate, multi-level, timeout actions) | Partial | High | Medium | **P1** | Implement on top of the journal |
| 8 | **Evaluation platform** (stored datasets, runs, scores; LLM judge + deterministic; online feedback; CI gate) | Partial | Very high | Medium | **P1** | Implement |
| 9 | **Retrieval v2** (true hybrid, reranker port, query rewrite, async ingestion) | Partial | High | Medium | **P1** | Implement |
| 10 | **Memory + context builder** (scoped memory service, token-budgeted context assembly) | Missing | High | Medium | **P1** | Implement narrow first |

Close behind: run event stream (SSE for workflows, P1), cost budgets per run (P1), PII
redaction port (P1), scheduling (P2), A2A endpoint (P2), MCP Tasks for long-running tools (P2).

---

## D. Quick wins (days, low risk)

| Item | Change | Why now |
|---|---|---|
| Wire MCP client via an `ExternalCapability : ICapability` adapter | Every external tool gets a descriptor (risk defaults to `HighRiskWrite` unless configured lower), permission, audit, trace, approval | Closes a latent bypass before someone wires it the easy way |
| Record provenance on runs | Add `AgentName`, `AgentVersion`, `PromptSha256`, `ModelId`, `PolicyVersion` columns or JSON to `WorkflowExecution` and steps | Makes every result explainable. It is the prerequisite for evaluation comparisons |
| Delete the `AgentPrompts` duplication | Move Analysis, Validation and Research prompts into `BuiltInAgents` definitions; workflows resolve them from `AgentRegistry` | One source of truth for prompts |
| Enforce `ModelCapabilities.ToolCalling` | `WorkbenchAgents.CreateFrom` refuses tools on a model configured as non-tool-calling | Stops the `llama3.2:1b`-style silent failure at build time |
| Token-based compaction | Replace character limits with a `ITokenCounter` (approximate tokenizer per model family) | Cheap, improves every model call |
| Async ingestion | Upload returns 202 and enqueues on the existing durable queue as a `document-ingest` job | Uses what exists; removes long requests |
| Persist tokens and cost per step | `TokenUsageChatClient` also writes to the current step scope | Enables per-run budgets and cost reports |
| Remove unused `Microsoft.Agents.AI.Workflows` pin | Package hygiene | SBOM accuracy |
| Handle `DbUpdateConcurrencyException` | `xmin` is mapped but no handler exists; map to 409 ProblemDetails and a bounded retry where the operation is idempotent | Open since the prior assessment (C#15) |
| Pipeline evals nightly in CI | Scheduled workflow with small model in a container | Regression signal without slowing PRs |

---

## E. Strategic enhancements (architecture changes), with designs

Each follows: Problem → Current → Gap → Design → .NET → API → Data → Security → Observability →
Testing → Migration → 3 use cases.

### E1. Core de-domaining: Platform Core + Modules (P0)

- **Problem:** Every new use case edits core projects.
- **Current:** Customer, Order and Incident entities, their permissions, intents and capabilities live in `Domain` and `Application`.
- **Gap:** No module boundary.
- **Design:** Keep the modular monolith (ADR-001 still right). Split into:
  ```
  Core (platform)                         Modules (use cases)
  ├─ Domain: TenantEntity, Result,        ├─ Commerce  (orders, customers)
  │  RiskLevel, CallerContext             ├─ Operations (incidents)
  ├─ Application: capabilities, agents,   └─ Research  (web research, code)
  │  runtime, policy, knowledge, eval
  ├─ AI, Infrastructure, Api
  ```
  A module contributes capabilities, permissions, agent definitions, workflow definitions, EF
  configuration and seed data through one registration interface.
- **.NET:**
  ```csharp
  public interface IWorkbenchModule
  {
      string Name { get; }
      void AddServices(IServiceCollection services, IConfiguration configuration);
      void ConfigureModel(ModelBuilder modelBuilder);           // module-owned tables
      IEnumerable<PermissionDescriptor> Permissions { get; }    // replaces static Permissions class
  }
  ```
  - Permissions become a registry (`PermissionRegistry`) with role mapping in configuration. Core keeps only platform permissions (`workflow.execute`, `knowledge.read`, `highrisk.execute`, `admin.manage`, `code.execute`, `research.execute`).
  - `RequestIntent` enum → `IntentCatalog` built from registered workflow and agent definitions (name + description + examples), so the router classifies over *installed* capabilities.
- **API:** unchanged; `/api/capabilities` and `/api/workflows/definitions` gain a `module` field.
- **Data:** module tables keep their migrations but in a module-owned `DbContext` or schema (`commerce.*`). The platform context no longer knows `Order`.
- **Security:** permissions are still validated at startup (unknown permission on a capability = refuse to start). Tenancy filters are applied by a shared `TenantEntity` convention.
- **Observability:** `module` tag on capability spans and metrics.
- **Testing:** architecture tests (NetArchTest or reflection) that Core does not reference any module; the existing 279 tests move with their module.
- **Migration:** move files first with no behaviour change, then introduce the registries; the seed stays under a `SampleModules` flag.
- **Use cases:** HR policy assistant (new module, no core change) · DevOps runbook executor · legal contract review.

### E2. Execution Journal + Checkpoint / Resume / Replay (P1)

- **Problem:** A crash or an approval wait restarts the run from the top, repeating model calls. Write idempotency already makes that safe; the remaining cost is time and tokens, which the new planner loop (several 13–35 s local model calls per run) makes significant. Replay is also limited to what the expiring trace kept.
- **Current:** Lease queue + heartbeat + reclaim; write idempotency prevents duplicate *effects* but not duplicate *work*.
- **Gap:** No durable step state.
- **Options considered:**

  | Option | Pros | Cons | Verdict |
  |---|---|---|---|
  | **Own journal in PostgreSQL** on the existing queue | Fits current lease, idempotency and tenancy; no new infra; provider-agnostic | We maintain it | **Choose** |
  | Microsoft Agent Framework workflow checkpoints | Maintained by Microsoft | Requires rewriting workflows into MAF graph executors; its checkpoint storage and our tenancy and approval model would overlap | Keep the journal shape compatible; revisit |
  | Durable Task extension / Temporal | Battle-tested durability | New infra (Durable Task Scheduler is Azure-leaning; Temporal is a new cluster); deterministic-replay constraints on AI code | Reject for now |

- **Design:** an append-only **run event log** is the single source of truth. Step display, traces, SSE and replay are all projections of it.
  ```
  Run ──▶ RunEvent(seq) ──▶ projections: Steps UI · SSE · Trace · Cost · Eval
          │
          ├─ RunStarted{provenance}
          ├─ PlanCreated{plan json, version}
          ├─ StepStarted / ModelCalled{model, promptSha, tokens, cost}
          ├─ CapabilityRequested / CapabilityCompleted{argsHash, resultRef}
          ├─ InterruptRaised{kind: approval|clarification|escalation}
          ├─ InterruptResolved{decision, editedArgs?}
          ├─ CheckpointSaved{planState, completedSteps, memoryRefs}
          └─ RunCompleted | RunFailed{reason} | RunCancelled
  ```
  - **Resume rule:** on reclaim, the runtime loads the last `CheckpointSaved`, marks completed steps done, and re-enters the loop. Model calls *after* the checkpoint are re-executed; completed steps are not.
  - **Replay rule:** "inspect replay" renders events; "re-run replay" re-executes against recorded tool results (no side effects) with a different prompt or model, which feeds evaluation (E8).
  - Checkpoint after every completed plan step and before every interrupt (cheap, since the plan is small JSON).
- **.NET:**
  ```csharp
  public interface IRunJournal
  {
      Task AppendAsync(Guid runId, RunEvent runEvent, CancellationToken cancellationToken);   // seq via unique (RunId, Sequence)
      IAsyncEnumerable<RunEvent> ReadAsync(Guid runId, long afterSequence, CancellationToken cancellationToken);
      Task<RunCheckpoint?> LatestCheckpointAsync(Guid runId, CancellationToken cancellationToken);
  }
  public abstract record RunEvent(Guid RunId, long Sequence, DateTimeOffset OccurredAt);
  ```
  `WorkflowContext.BeginStepAsync/CompleteStepAsync` become thin wrappers that append events, so existing workflows keep working.
- **API:** `GET /api/runs/{id}/events?after=` (JSON) · `GET /api/runs/{id}/stream` (SSE) · `POST /api/runs/{id}/pause|resume|cancel` · `POST /api/runs/{id}/replay` (Admin, sandboxed: tool results served from the journal).
- **Data:** `RunEvents(Id, TenantId, RunId, Sequence, Type, MetadataJson, TraceRef, CreatedAt)` with a unique `(RunId, Sequence)`; `RunCheckpoints(RunId, Sequence, StateJson)`. Checkpoint state holds the plan and step results needed to continue, with the same retention as the run itself.
- **Security:** tenant filter; replay never executes writes (served from recorded results); pause and resume need run ownership or `admin.manage`.
- **Payload rule (keeps the Phase 1b trade-off):** events carry ids, hashes, statuses, token counts and references. Prompts, arguments and results stay in the opt-in, self-expiring trace store. After a trace expires a run can still resume from its checkpoint but cannot be fully replayed, and the UI says so.
- **Observability:** events carry trace and span ids; metrics for resumes, checkpoint lag and replay counts.
- **Testing:** kill-the-worker tests (existing negative-flow style); property test that projection(events) = step table; resume does not repeat completed-step model calls (fake chat client call counter).
- **Migration:** phase 1 dual-writes events alongside `WorkflowStep`; phase 2 derives `WorkflowStep` from events; phase 3 enables resume per workflow with a `SupportsCheckpointing` flag.
- **Use cases:** document batch processing that resumes at file 312 of 500 · support workflow waiting 2 days for approval · multi-hour research agent after a deploy.

### E3. Generic Agent Runtime (P0)

- **Problem:** The loop exists only inside `GoalWorkflow`, bound to the `data` agent and order capabilities.
- **Design:** one runtime that executes an **Agent Contract**; workflows become thin or declarative.
  ```
  AgentContract ─▶ Runtime.RunAsync(goal, caller)
     │                 │
     │   ┌─────────────▼──────────────┐
     │   │ Context Builder (E10)      │
     │   │ Planner (optional)         │──▶ Journal (E2)
     │   │ Act: agent turn + tools    │──▶ CapabilityInvoker (unchanged kernel)
     │   │ Observe: structured result │
     │   │ Evaluate: goal check       │──▶ deterministic checks first, critic model second
     │   │ Replan / Interrupt / Stop  │──▶ Human Interaction (E7)
     │   └────────────────────────────┘
     └─ Budget guard (steps, tool calls, tokens, cost, wall time)
  ```
- **Agent Contract** (extends existing `AgentDefinition`, still config):
  ```csharp
  public sealed class AgentDefinition   // existing fields kept
  {
      public string Name { get; set; } = "";
      public string Version { get; set; } = "v1";
      public string Instructions { get; set; } = "";
      public string ModelRole { get; set; } = "Chat";
      public IList<string> Capabilities { get; set; } = [];
      // new
      public ExecutionMode Mode { get; set; } = ExecutionMode.SingleTurn;     // SingleTurn | ToolLoop | PlanAndExecute
      public AgentBudget Budget { get; set; } = new();                        // MaxSteps, MaxToolCalls, MaxTokens, MaxCostUsd, MaxDuration
      public IList<string> KnowledgeScopes { get; set; } = [];                // collections or tags it may retrieve from
      public MemoryPolicy Memory { get; set; } = MemoryPolicy.None;           // None | Conversation | User | Tenant
      public string? OutputSchema { get; set; }                               // registered schema name, validated
      public IList<string> Evaluators { get; set; } = [];                     // e.g. "grounded", "schema", "critic:validation"
      public IList<string> SubAgents { get; set; } = [];                      // delegation allow-list (E-P2)
  }
  ```
  - **Budgets only tighten** (same rule as `WorkflowLimits` today).
  - **Evaluate step:** after the plan completes, run the evaluators. Deterministic ones first (schema valid, citations valid, required facts present), then an optional critic (existing `validation` agent). Failure → replan (bounded) → else answer with explicit "not established" (today's honest-output style).
  - **Interrupts** are first-class results of a step (`NeedsApproval`, `NeedsClarification`, `BudgetExhausted`), all journaled, so the run suspends without holding a thread.
- **Framework stance:** keep `ChatClientAgent` for the tool loop (ADR-003 still holds). The runtime owns planning, evaluation, budgets and durability, because those must be tenant-aware and journaled.
- **API:** `POST /api/agents/{name}/runs` {goal, inputs} → 202 {runId} · `GET /api/agents` (contracts, without instructions for non-admins).
- **Security:** capability narrowing stays subtract-only; sub-agent delegation inherits the caller and never gains capabilities; the budget guard is deterministic code.
- **Observability:** span per loop iteration (`agent.iteration`), attributes: agent name and version, iteration, decision (act, replan, interrupt, stop).
- **Testing:** runtime unit tests with a scripted fake model (plan → fail → replan → evaluate pass); eval datasets per agent contract.
- **Migration:** implement the runtime; re-express `goal` and `order-status` as contracts; keep `incident-investigation` and `deep-research` as coded workflows that call the runtime for their sub-steps.
- **Use cases:** internal copilot over installed modules · data-analysis agent with the code sandbox · onboarding checklist agent with clarification interrupts.

### E4. Provenance & Versioning (P0, quick win part of E2)

- `RunStarted` records: agent name and version, **SHA-256 of the fully rendered instructions** (catches config edits without a version bump), model ids per role, capability schema hashes, policy snapshot version, embedding version and index generation, and the prompt template ids used by structured calls.
- `GET /api/runs/{id}/provenance` answers "which agent, prompt, model, tools, policies and knowledge produced this?"
- Prompt registry: start with **config and file-based prompts plus hashes**, not a prompt CMS. Environment promotion = config promotion through Git, which you already review. A/B testing is a P2 item on top of eval (E8).

### E5. MCP client inside the capability kernel (P0)

- **Design:** `ExternalMcpCapability : ICapability` created per allow-listed tool at startup (or on a refresh):
  - Descriptor from config: `Risk` (**default `HighRiskWrite`**, lowered explicitly per tool), `RequiredPermission` (default `admin.manage` until configured), timeout, `ExposeViaMcp=false`.
  - Input schema from the server, **validated with a JSON Schema validator** before the call (today the base class validates typed arguments only).
  - Result stays fenced as untrusted data (keep `SanitisedMcpTool` logic).
  - Registry becomes refreshable: `CapabilityRegistry` over `ICapabilitySource` (static DI + MCP sources), snapshot swapped atomically, with a schema-hash change → log and audit.
- **Auth:** per-server credentials from Key Vault or user-secrets; for MCP spec 2026-07-28 OAuth servers, support **on-behalf-of the tenant's service principal, not the end user's token pass-through**, unless the tool is explicitly user-delegated.
- **Tenant isolation:** server config may be tenant-scoped (`Mcp:Servers[].Tenants`).
- **Later (P2):** MCP **Tasks** for long-running tools map naturally to journal interrupts (`InterruptRaised{kind: externalTask}`).
- **Use cases:** GitHub or Jira tools for a DevOps agent · a CRM vendor's MCP server for support · an internal data-warehouse MCP server for analysis.

### E6. Policy Engine v2 (P1)

- **Problem:** Policy can disable or role-narrow but cannot say "refund ≤ ₹5,000 auto, above needs a manager, above ₹50,000 needs two approvers" or "customer PII tools deny outside business region".
- **Design:** deterministic rules evaluated **after** the existing `CapabilityAuthorizer` (which stays as the absolute floor):
  ```
  Authorizer (floor: permission, risk, allow-lists)  ──deny──▶ stop
        │ allow / approval
        ▼
  PolicyEngine(rules for tenant, capability, arguments, caller, context)
        ▼
  Decision: Allow | Deny(reason) | RequireApproval(levels, approverRole, timeout) | Escalate(queue)
  ```
  - **Monotonic:** a rule can only make the outcome *stricter* than the floor (keeps the current "policy only subtracts" invariant). `Allow` from a rule never overrides a floor `ApprovalRequired`.
  - Rule language: **small typed JSON conditions** (`argument.amount > 5000`, `caller.role in [...]`, `data.classification == "pii"`, `time.outsideHours`), compiled and validated at save time. No embedded scripting and **no LLM**.
  - Consider **Cedar** or **OPA** only if rules outgrow this; note it in an ADR but don't adopt now.
- **Data:** `PolicyRules(TenantId, Capability, Priority, ConditionJson, Effect, Version, UpdatedBy)`; snapshot version recorded in provenance.
- **Testing:** table-driven rule tests plus a monotonicity property test (random rules never loosen the floor).
- **Use cases:** refunds by amount · bulk email only with an approval above 100 recipients · data export blocked for contractors.

### E7. Human Interaction v2 (P1)

- Interrupt kinds: `Approval` (existing), **`ApproveWithEdits`** (the approver edits arguments → new hash → requester or policy re-check), **`Clarification`** (the agent asks the requester a question; the run suspends), **`Escalation`** (routes to a role queue), **`Review`** (post-hoc sign-off on output before release).
- Multi-level: `RequireApproval(levels: 2, distinctApprovers: true)`.
- Timeouts with an explicit action: `expire → reject | escalate | auto-cancel`. **Never auto-approve.**
- Delegation: an approver may delegate to a named user holding the same grant (audited).
- Everything is a journal event, so the UI inbox is a projection. Add notifications via a port (`INotificationSender`: email, Teams or Slack webhook) later.
- **Use cases:** support refund with edited amount · research agent asking "which region?" · contract clause change needing legal + finance.

### E8. Evaluation Platform (P1, very high value)

- **Problem:** The current suite is excellent offline, but results are not stored or comparable, there is no judge for open-ended quality, and nothing comes back from production.
- **Design:**
  ```
  Dataset (versioned JSONL or DB) ─▶ EvalRun(target: agent@version | prompt hash | model | retrieval cfg)
       ─▶ executes via Runtime (journal, replay mode for tool results when available)
       ─▶ Evaluators: deterministic (existing scorer) · schema · citation validity · retrieval (recall@k, MRR)
                      · LLM judge (groundedness, relevance, tool-choice) with rubric + reference
       ─▶ Scores stored ─▶ Compare(run A vs B) ─▶ CI gate (thresholds) / dashboard
  Production: user feedback 👍/👎 + reason, sampled online judge ─▶ becomes new dataset cases (with review)
  ```
  - **Evaluate `Microsoft.Extensions.AI.Evaluation`** (quality and safety evaluators, response caching, reporting) as the evaluator implementation. It fits the existing M.E.AI stack; wrap it behind `IEvaluator` so it stays replaceable.
  - **Gate vs advisory (per prior decision):** the CI gate stays deterministic (scorer, schema, citations, retrieval metrics, security at 100%). LLM-judge scores are **reported, never gating**, and only run when a judge model is configured in a cloud-optional profile.
  - **Judge hygiene:** a different model or role from the one under test; pairwise comparison over absolute scores; calibrate against ~50 human-labelled cases; report agreement rate; never the only gate for security (security stays deterministic at 100%).
- **Data:** `EvalDatasets`, `EvalCases`, `EvalRuns`, `EvalResults(Case, Metric, Score, Evidence)`, `Feedback(RunId, UserId, Rating, Reason)`.
- **API:** `POST /api/evals/runs`, `GET /api/evals/runs/{id}`, `GET /api/evals/compare?a=&b=`, `POST /api/runs/{id}/feedback`.
- **CI:** PR = hygiene + contracts (as today); nightly = pipeline evals on the pinned local model; release = deterministic compare against the baseline, fail on a regression beyond the tolerance. Judge results are attached to the report, not to pass/fail.
- **Use cases:** prompt change for the support agent · swapping qwen for a hosted model · chunk-size change in RAG.

### E9. Retrieval v2 (P1)

| Capability | Genericity | Readiness | Complexity | Decision |
|---|---|---|---|---|
| **True hybrid** (lexical candidates from the corpus, not just the vector top-N): Postgres `tsvector` over existing chunk rows, or Qdrant sparse vectors / Azure AI Search native hybrid behind `IVectorStore` | High | High | Low-med | **P1 implement** |
| **Reranker port** `IReranker` with **cloud-optional** implementations (e.g. Azure AI Search semantic ranker) | High | High | Medium | **P2**, port only; no local cross-encoder (8 GB budget, prior decision) |
| **Async ingestion** on the durable queue, delete propagation, re-index job per embedding version | High | High | Low | **P1** |
| Query rewriting / multi-query (fast model, bounded to 3 queries) | High | Med | Low | **P1** behind a flag, measured by retrieval eval |
| Structure-aware chunking (headings, tables) + parent-child retrieval | Med-high | High | Medium | **P2** |
| Contextual chunk enrichment (chunk summary prefix at ingest) | Med | Med | Medium (ingest cost) | **P2**, eval-gated |
| HyDE | Med | Med | Low | **P3** experiment only |
| Retrieval caching (tenant+ACL-keyed) | Med | Med | Low | **P2** (see caching rules) |
| OCR (scanned PDFs) | Med | Med | Medium | **P2** port (`IOcrEngine`) |
| Knowledge graph / GraphRAG | Low-med | Low | High | **Future**, only for proven multi-hop needs |

Retrieval must stay **ACL-filtered inside the store query** (already true; keep it true for every new strategy, including sparse and graph).

### E10. Memory + Context Builder (P1)

- **Memory service** (a port, not a table):
  ```csharp
  public interface IMemoryStore
  {
      Task WriteAsync(MemoryItem item, CancellationToken cancellationToken);   // scope: Conversation|User|Agent|Tenant; kind: Fact|Preference|Episode
      Task<IReadOnlyList<MemoryItem>> RecallAsync(MemoryQuery query, CancellationToken cancellationToken); // semantic + recency + scope filter
      Task ForgetAsync(MemoryScope scope, string key, CancellationToken cancellationToken);
  }
  ```
  - Short-term = conversation + journal (exists). Structured state = checkpoint (E2). Episodic = derived from completed runs (goal, plan shape, outcome, failure reason) for "strategies that worked". Semantic long-term = explicit facts and preferences.
  - **Writes are capabilities** (`remember_fact`, LowRiskWrite), so they are audited, policy-controlled and deletable. There is no silent model-driven write path.
  - Storage: Postgres rows + vectors in the existing vector store under a `memory` collection with tenant and user filters. No new database.
  - **Governance:** retention per scope, user-visible list and delete, PII classifier before persist, never cross-user recall.
- **Context Builder:** one component that assembles every model call:
  ```
  sources: instructions · task · plan state · memory · retrieved chunks · tool results · history
     → dedupe → rank (relevance × recency × trust) → compact tool JSON (never summarise history: whole contiguous turns, per Phase 1a)
     → token budget per section (from ModelCapabilities.ContextTokens) → provenance map → messages
  ```
  - Trust tiers stay explicit (system > app > user > untrusted data fences), which is your existing injection model made structural.
  - Adopt **provider prompt caching** where supported by putting stable sections first.
- **Use cases:** support agent remembering a customer's preferred channel · research agent reusing a successful source strategy · copilot respecting user formatting preferences.

---

## F. Other capabilities: classification and decision

| Capability | State | Priority | Decision and reason |
|---|---|---|---|
| Run event stream (SSE for workflows and agents) | Partial (chat only) | **P1** | Projection of the journal; replaces polling |
| Cost budgets per run, agent and user (tokens + currency) | Partial | **P1** | Extend the quota middleware to read the run budget from the ambient context |
| Model routing policy (capability + context size + cost + latency) + **per-tenant provider** | Missing | **P1** | `IModelSelectionPolicy` choosing a role→model with a candidate list, optionally per tenant (prior plan §D: one provider process-wide); configured, not learned |
| Reasoning-model controls (reasoning effort, thinking budget per role) | Missing | **P1** | Pass through `ChatOptions.AdditionalProperties` per role config; the Planner and critic benefit most |
| PII detection / redaction port | Missing | **P1** | `IPiiDetector` (regex baseline + optional Presidio/Azure AI Language) on traces, memory writes and outbound prompts to external providers |
| Prompt-injection classifier port | Missing | **P2** | `IInjectionClassifier` (e.g. Azure Prompt Shields or a local guard model) as *signal*, never as the control; the control stays capability authorization |
| Per-capability output schema + validation | Missing | **P1** | Add `OutputSchema` to the descriptor; validate before returning to the model |
| Tool search / progressive tool disclosure | Missing | **P2** | When modules add 100+ capabilities, expose a `find_capability` meta-tool plus top-k relevant tools instead of all schemas |
| "Skills" (packaged instructions + capabilities + evals per task type) | Missing | **P2** | Natural extension of Agent Contract + module; loaded on demand into context |
| Scheduling (scheduled agents, re-index, nightly evals) | Missing | **P2** | Postgres-backed schedule table feeding the existing queue; the run carries a service identity with an explicit tenant (closes the "unmetered" residual risk) |
| Multi-agent delegation (manager → sub-agents) | Partial | **P2** | Only as `SubAgents` allow-list inside the runtime: isolated context, inherited caller, shared budget. No free-form group chat |
| Agent communication contract (internal) | Missing | **P2** | `AgentTask` / `AgentResult` / `AgentError` records with correlation, parent run id and tenant; the same shape used for A2A |
| A2A protocol endpoint | Missing | **P2** | Expose selected agent contracts as A2A agents (agent card + task API) through the same invoker and policy; consume external A2A agents as capabilities |
| MCP spec 2026-07-28 features (Tasks, OAuth/OIDC, stateless core) | Unknown for SDK 2.2.0 | **P2** | Verify SDK support; adopt Tasks for long-running tools via journal interrupts |
| Semantic cache | Missing | **P3** | Only embeddings (safe, content-addressed) now. Response cache only for tenant-scoped, ACL-free, non-time-sensitive, no-tool answers, keyed by tenant + prompt hash + model + index generation |
| Browser / computer use | Missing | **Reject (now)** | Per prior plan §F. If revisited: sandboxed Playwright container, domain allow-list reusing `OutboundUrlPolicy`, action limits, approval for form submits, HighRiskWrite by default |
| Code execution expansion (data analysis with files) | Partial | **P2** | Mount read-only input files and bounded output artifacts; stay Docker-isolated; consider gVisor or remote sandbox before any hosted deploy (socket mount issue already documented) |
| Multimodal documents (images in PDFs, tables) | Partial | **P2** | Via the ingestion pipeline (vision-model captioning at ingest, eval-gated) |
| Speech / realtime voice agents | Missing | **P3** | Only if a product use case appears; the runtime and journal already make it an "experience" layer |
| Knowledge graphs | Missing | **Future** | Complementary retriever behind the same port when multi-hop failures are measured |
| Fine-tuning / training pipeline | Missing | **Reject (now)** | No dataset or ops maturity; eval + prompts + routing give more per unit effort |
| Microservices, Kafka, Kubernetes, separate orchestration engine | — | **Reject** | Single Postgres-backed journal and queue meet the load; ADR-001 holds |
| Agent swarms / autonomous group chat | — | **Reject** | Cost and latency multiply with no measured benefit (ADR-003 rationale still valid) |
| Separate "AI Gateway" service | Partial (in-process pipeline) | **Reject as a service, keep as in-process layer** | The `IChatClient` middleware pipeline *is* the gateway. Formalise it (routing policy, budgets, PII, caching, fallback) without a network hop |
| Agent / capability marketplace UI | Missing | **Future** | Modules + contracts + versioning are the prerequisite; a marketplace is packaging on top |
| Public SDK packages (`AI.Workbench.*` NuGet) | Missing | **Future** | Only after module boundaries stabilise (E1). Splitting now would freeze the wrong seams |

---

## G. Architecture risks (current decisions that limit growth)

| Risk | Impact | Mitigation |
|---|---|---|
| Domain entities and permissions in core | Every use case forks core | E1 |
| Recovery = re-execution | Cost; long runs impractical; approval waits replay work | E2 |
| Four overlapping execution records (steps, traces, activity, idempotency) | Drift; no single truth for replay or eval | Journal as source, others as projections |
| MCP client registered but unwired; natural wiring bypasses invoker | Governance hole the day someone uses it | E5 |
| Prompts duplicated (`AgentPrompts` vs `BuiltInAgents`) and unversioned on runs | Unexplainable results after edits | E4 + quick win |
| Hybrid retrieval is re-scoring, not recall | Keyword-exact documents silently missed | E9 |
| `CapabilityRegistry` fixed at startup, DI-only | Blocks external, MCP and module capabilities | `ICapabilitySource` snapshot registry |
| Character-based limits everywhere | Wrong for multilingual text and different tokenisers; wastes context | Token counter + context builder |
| Background worker in the API process | API deploys interrupt runs (fine once resumable) | Journal first; optional separate worker host later (same code, different `Program`) |
| Local 1.5B default drives design constraints | Some patterns (critic, judge, multi-query) look "too slow" locally | Role-based config: hosted model for Reasoning/Judge roles in non-local profiles |
| Tokens in sessionStorage, no server-side revocation (documented) | Real-user blocker | MSAL + Entra (already planned); short-lived tokens + revocation list for approvals |
| `ModelContextProtocol` 2.2.0 vs MCP 2026-07-28 spec | Interop with newer servers (OAuth, Tasks) | Verify and upgrade in Phase 6 |
| Ports `ITenantProvider` and `IDocumentStorage` declared in Infrastructure | Can't be swapped from Application (prior plan §D, still open) | Move to Application during E1 |
| No `DbUpdateConcurrencyException` handling | A concurrent edit surfaces as a 500 | Quick win (section D) |
| Recap said "SSE for runs" was delivered | Workflow runs are poll-only in code | Treat run event stream as open (P1) |

---

## H. Target architecture

```
                               AI WORKBENCH
 ┌──────────────────────────────────────────────────────────────────────────┐
 │ EXPERIENCE        Chat · Run console (SSE) · Approvals/Inbox · Knowledge │
 │                   Eval dashboard · Admin (policy, agents, modules)       │
 │                   Surfaces: REST · SSE · MCP server · A2A (P2)           │
 ├──────────────────────────────────────────────────────────────────────────┤
 │ AGENT RUNTIME     Agent Contracts ─▶ Context Builder ─▶ Plan ─▶ Act      │
 │                   ─▶ Observe ─▶ Evaluate ─▶ Replan / Interrupt / Stop    │
 │                   Budget Guard · Sub-agent delegation (bounded)          │
 ├───────────────────────┬───────────────────────┬──────────────────────────┤
 │ AI GATEWAY (in-proc)  │ CAPABILITY KERNEL     │ KNOWLEDGE & MEMORY       │
 │ Model selection policy│ Registry (sources:    │ Ingestion (async)        │
 │ Fallback · Reasoning  │  modules, MCP, A2A)   │ Hybrid + rerank + rewrite│
 │ controls · Structured │ Schema validation     │ ACL-filtered retrieval   │
 │ output · Token/cost   │ Authorizer (floor)    │ Memory service (scoped)  │
 │ metering · PII redact │ Policy Engine v2      │ Citations & provenance   │
 │ · Prompt caching      │ Idempotency · Timeouts│                          │
 ├───────────────────────┴───────────┬───────────┴──────────────────────────┤
 │ GOVERNANCE                        │ EXECUTION ENGINE                     │
 │ Identity/RBAC · Tenancy · Audit   │ Run Journal (event log) + Checkpoints│
 │ Guardrails (input/context/output) │ Durable queue (lease/heartbeat)      │
 │ Human Interaction v2 · Retention  │ Resume · Pause · Cancel · Replay     │
 │                                   │ Scheduler (P2)                       │
 ├───────────────────────────────────┴──────────────────────────────────────┤
 │ EVALUATION & OBSERVABILITY  Datasets · Eval runs · Judges · Feedback     │
 │                             OTel traces/metrics · Provenance · Cost      │
 ├──────────────────────────────────────────────────────────────────────────┤
 │ MODULES (pluggable)   Commerce · Operations · Research · <your module>   │
 ├──────────────────────────────────────────────────────────────────────────┤
 │ INFRASTRUCTURE  PostgreSQL · Redis · Qdrant/AI Search · Blob · Ollama/   │
 │                 Azure OpenAI/OpenAI · Docker sandbox · MCP/A2A peers     │
 └──────────────────────────────────────────────────────────────────────────┘
```

**Deterministic vs probabilistic boundary (unchanged principle, made structural):**
the model decides intent, plan, tool choice, wording and critique. Deterministic code decides
authorization, tenancy, policy, budgets, state transitions, idempotency, audit, retrieval ACL,
memory writes and approvals.

---

## I. Implementation roadmap

Each phase ends with the existing rule: compiles, tests pass, exercised at runtime, recorded in PROGRESS.

### Phase 1 — Foundation (de-domain + provenance + kernel gaps)
1. Quick wins from section D (MCP via invoker, prompt de-duplication, ToolCalling enforcement, token counter, per-step tokens, async ingestion, unused package).
2. E4 provenance on runs.
3. E1 module split: `IWorkbenchModule`, `PermissionRegistry`, `IntentCatalog`; move Commerce and Operations out of core; architecture tests.
4. `ICapabilitySource` + snapshot registry; per-capability output schema.
- **Exit:** a sample "HR Policy" module added with zero core edits; every run shows provenance.

### Phase 2 — Agent Runtime + Durable Execution (checkpointing is cost-driven, P1)
1. E2 Run Journal (dual-write → projections → resume per workflow).
2. E3 Agent Runtime with evaluate step, interrupts and budgets (tokens + cost).
3. Run SSE stream + pause/resume/cancel endpoints; UI run console reads events.
4. Re-express `goal` and `order-status` as contracts.
- **Exit:** kill the worker mid-run → resumes without repeating completed steps; approval wait resumes from checkpoint.

### Phase 3 — Knowledge + Memory + Context
1. E9 true hybrid + reranker port + query rewrite (flagged) + re-index job.
2. E10 Context Builder (token budgets, compaction, trust tiers, prompt-cache-friendly ordering).
3. E10 Memory service (conversation summary, user facts via capability, episodic from journal).
- **Exit:** retrieval eval shows recall improvement on a keyword-heavy set; memory visible and deletable per user.

### Phase 4 — Reliability + Evaluation
1. E8 Evaluation platform (stored runs, compare, judge with calibration, feedback endpoint).
2. Nightly pipeline evals in CI; release gate vs baseline.
3. Replay (inspect + re-run-with-recorded-tools) for debugging and eval.
4. Model selection policy + reasoning controls; embedding cache.
- **Exit:** a prompt change PR shows a scored diff against baseline before merge.

### Phase 5 — Governance + Security
1. E6 Policy Engine v2 (monotonic conditional rules, versioned).
2. E7 Human Interaction v2 (edit-approve, clarify, escalate, multi-level, timeouts, notifications port).
3. PII detection/redaction port; injection classifier as signal; memory and trace retention policies.
4. Entra ID + MSAL frontend (already the documented first step before real users).
- **Exit:** threat-model update with new residual risks; security eval stays 100%.

### Phase 6 — Advanced (only where measured need exists)
1. Scheduler (scheduled agents, re-index, nightly evals) with service identities.
2. Bounded sub-agent delegation; internal agent task contract.
3. A2A endpoint for selected agents; MCP SDK upgrade for 2026-07-28 spec features (Tasks, OAuth).
4. Prototypes (P3): sandboxed browser capability, semantic response cache, structure-aware + multimodal ingestion, voice.
- **Exit:** each prototype has an ADR with an adopt/reject decision based on eval results.

---

## J. The answer to "what should AI Workbench become in 2–3 years?"

A **governed AI execution platform**: installable modules contribute capabilities, agents and
knowledge; one runtime executes agent contracts as durable, resumable, replayable journals; every
action passes one capability kernel and a monotonic policy engine; humans interrupt and steer
through first-class interactions; and every result carries provenance and is continuously
evaluated. Models, vector stores, MCP/A2A peers and clouds are replaceable adapters.

That design absorbs what is coming (stronger reasoning models, agent-native models, longer
context, multimodal, more MCP/A2A tools) because it depends only on capability contracts, budgets,
the journal and evaluation, not on how any particular model behaves today.

**Autonomy is granted per capability, per risk and per policy, measured by evaluation, and always
observable. It is never granted by the model itself.**

---

## K. Decisions needed from you before implementation

1. **Module split first (Phase 1)?** It is the highest-leverage change but touches many files. The alternative is starting with the journal (Phase 2) on the current layout.
2. **Durability approach:** own the Postgres journal (recommended) or adopt Microsoft Agent Framework workflows + checkpoints (a bigger rewrite, less code owned).
3. **Cloud-optional model profile** for Reasoning/Judge roles. The local free path stays the default (your constraint); the profile only improves critic, advisory judge and query rewrite quality where a hosted model is available.
4. **Keep the sample Commerce/Operations modules** as demos, or replace them with a different reference use case.

---

### Sources (external, for the technology check)
- [MCP 2026-07-28 Specification](https://blog.modelcontextprotocol.io/posts/2026-07-28/) · [MCP Tasks SEP](https://github.com/modelcontextprotocol/modelcontextprotocol/blob/main/seps/2663-tasks-extension.md) · [MCP roadmap](https://blog.modelcontextprotocol.io/posts/mcp-roadmap/)
- [Agent Framework workflow checkpoints](https://learn.microsoft.com/en-us/agent-framework/workflows/checkpoints) · [Durable Task extension for Agent Framework](https://learn.microsoft.com/en-us/azure/durable-task/sdks/durable-agents-microsoft-agent-framework) · [Durable Workflows in Agent Framework (.NET Blog)](https://devblogs.microsoft.com/dotnet/durable-workflows-in-microsoft-agent-framework/)
- [A2A under the Linux Foundation](https://www.linuxfoundation.org/press/linux-foundation-launches-the-agent2agent-protocol-project-to-enable-secure-intelligent-communication-between-ai-agents) · [A2A first-year adoption](https://www.linuxfoundation.org/press/a2a-protocol-surpasses-150-organizations-lands-in-major-cloud-platforms-and-sees-enterprise-production-use-in-first-year)
