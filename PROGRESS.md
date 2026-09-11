# Universal AI Workbench - Progress

Legend: `[ ]` planned · `[~]` in progress · `[x]` complete (verified running) · `[!]` blocked

Nothing is marked `[x]` until it compiles, its tests pass, and it has been exercised at runtime.

## Phase 0 - Repository + architecture  `[x]`
- [x] Solution, modular-monolith project layout, central package management
- [x] Options model (AI, Workflow, Security, Rag, Features) with validate-on-start
- [x] Result/Error pattern for expected failures
- [x] Security primitives (RiskLevel, Permissions, CallerContext)
- [x] AI composition root - provider switching via `AI:Provider` only
- [x] Model routing by logical role (Chat/Fast/Reasoning/Vision)
- [x] Shared AI middleware pipeline (logging, OpenTelemetry, token usage, function invocation)
- [x] Correlation IDs bound to W3C trace context
- [x] Structured JSON logging (Serilog)
- [x] OpenTelemetry traces + metrics with OTLP export
- [x] Health checks: `/health/live`, `/health/ready`, `/health`
- [x] Docker Compose: PostgreSQL, MongoDB, Redis, Qdrant, Ollama, optional OTel collector
- [x] Least-privilege read-only PostgreSQL role for AI data tools
- [x] Dev scripts (PowerShell + bash), `.env.example`, `.gitignore`
- [x] Unit tests green

Verified: API starts, `/health/live` -> 200, `/health/ready` -> 503 while Ollama is down
(correct - readiness must fail when a critical dependency is missing), correlation id present
in response header and every log line, OpenAPI document served.

## Phase 1 - Basic AI  `[ ]`
- [ ] `/api/chat` non-streaming
- [ ] `/api/chat` streaming (SSE)
- [ ] Prompt size guardrail + input validation
- [ ] Chat integration verified against local Ollama

## Phase 2 - Tool calling  `[ ]`
- [ ] Capability registry (schema, risk, permission, handler)
- [ ] Authorization pipeline executed before any tool runs
- [ ] `GetOrderStatus`, `GetCustomer`
- [ ] Structured output with validation

## Phase 3 - Database  `[ ]`
## Phase 4 - RAG  `[ ]`
## Phase 5 - Agents  `[ ]`
## Phase 6 - Workflow engine  `[ ]`
## Phase 7 - MCP  `[ ]`
## Phase 8 - Deep research  `[ ]`
## Phase 9 - Documents  `[ ]`
## Phase 10 - Human-in-the-loop  `[ ]`
## Phase 11 - Security hardening  `[ ]`
## Phase 12 - Resilience  `[ ]`
## Phase 13 - Observability  `[~]` (baseline delivered in Phase 0)
## Phase 14 - Evaluation  `[ ]`
## Phase 15 - Cloud profile  `[~]` (Azure OpenAI / OpenAI adapters wired; untested against real endpoints)
## Phase 16 - Production hardening  `[ ]`

## Known gaps
- Azure OpenAI and OpenAI provider paths compile and are wired, but have not been executed
  against live endpoints. Only the Ollama path is runtime-verified.
- Frontend not started.
