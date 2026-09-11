# ADR-006: Local-first, free-by-default AI

Status: Accepted · Date: 2026-09-11

## Problem

The platform must be fully runnable by a developer with no paid API key, while keeping a credible path to a production cloud deployment.

## Decision

Ollama is the default provider, running as a Docker Compose service alongside PostgreSQL, MongoDB, Redis and Qdrant. A companion `ollama-pull` service downloads the configured chat and embedding models on first `docker compose up`, so setup is one command rather than a manual checklist. No OpenAI or Azure key is required for any default code path.

## Alternatives rejected

- **Requiring an API key.** Blocks evaluation, and makes the test suite cost money to run.
- **A canned or mocked model.** Would not exercise real tool calling or streaming, so local mode would not actually prove the system works.

## Tradeoffs

- Local models are weaker. Structured-output adherence and tool-selection accuracy are lower than a frontier model, so validating model output is mandatory rather than optional — which is the correct production posture regardless of provider.
- First run downloads several GB of model weights.
- Ollama must be treated as a critical dependency in readiness when it is the active provider, and excluded from readiness when it is not. The health-check registration is therefore conditional on `AI:Provider`.

## How it fails

If Ollama is down, `/health/ready` reports 503 and a load balancer stops routing traffic. Liveness deliberately does not check it, so the process is not restarted because of a dependency outage.

## How it is tested

Readiness behaviour is asserted both ways: healthy when the runtime answers, unhealthy when it does not. Evaluation suites run against the local model so that quality regressions are catchable without spend.
