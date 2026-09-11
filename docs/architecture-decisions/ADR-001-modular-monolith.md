# ADR-001: Modular monolith over microservices

Status: Accepted · Date: 2026-09-11

## Problem

The platform hosts many workflows (chat, RAG, incident investigation, research, document analysis) that share the same AI engine, security model, and persistence. We need module boundaries that let workflows evolve independently without paying distributed-systems costs.

## Decision

A single deployable ASP.NET Core application with internal module boundaries expressed as separate projects: `Domain`, `Application`, `AI`, `Infrastructure`, `Api`. Dependencies point inward. Background work runs in-process via hosted services, with state persisted in PostgreSQL.

## Alternatives rejected

- **Microservices per workflow.** The workflows share the capability registry, authorization pipeline and workflow state. Splitting them would turn in-process authorization checks into network calls, each of which becomes a new place to get tenant isolation wrong.
- **A single project.** No boundary enforcement; provider-specific code would leak into business logic, which is exactly what the configuration-driven provider switch exists to prevent.

## Tradeoffs

- One deployment unit: a misbehaving workflow can affect the whole process. Mitigated by per-workflow limits (steps, tool calls, timeout) and bounded concurrency.
- Scaling is coarse-grained — everything scales together.

## How it scales

Vertically first, then horizontally behind a load balancer. That requires the API to stay stateless: workflow state lives in PostgreSQL, cache in Redis, and no critical state is held in memory. If one module later needs independent scale, its project boundary is already the seam to extract along.

## How it fails

Process failure takes down all workflows. Readiness checks gate traffic; optional dependencies (web search, Sentry) are deliberately excluded from readiness so they cannot cause an outage.

## How it is secured

One trust boundary is easier to reason about. Every capability passes through a single authorization pipeline rather than N independently implemented ones.

## How it is tested

Module boundaries are project references, so an illegal dependency is a compile error. Integration tests run the real host against Testcontainers-backed dependencies.
