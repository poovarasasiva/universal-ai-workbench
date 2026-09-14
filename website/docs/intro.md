---
id: intro
title: What AI Workbench is
sidebar_label: What it is
sidebar_position: 1
slug: /
---

# AI Workbench

An agentic AI platform: a chat assistant and a set of multi-step workflows that can look things up
in your own data, take actions on your behalf, and stop for a human before doing anything
destructive.

It runs entirely on your machine, free, with no API key — a local model through Ollama, PostgreSQL,
Qdrant, MongoDB, Redis and SearxNG in Docker. The same code runs against Azure OpenAI by changing
configuration, with no `if (provider == ...)` anywhere in the business logic.

## The idea it is built around

Three sentences decide almost every design question in this codebase:

> **The AI decides *what* capability it needs.**
> **The application decides *whether* it is allowed.**
> **Deterministic code decides *how* it happens.**

A language model is treated as an untrusted component that is very good at deciding intent. It
never touches a database, a filesystem, a credential, or the network directly. It asks for a
*capability* by name, with arguments; the platform then checks who is asking, whether that
capability is enabled for their tenant, whether their role may use it, and whether the action is
risky enough to need a person's approval. Only then does ordinary C# run the thing.

This is why the interesting code is not the prompt. It is the gate in front of it.

## What you can do with it

| Feature | What it does |
|---|---|
| **Chat** | Ask about an order, a customer, an incident. The assistant calls capabilities to look the answer up rather than recalling it, and shows you which ones it called |
| **Knowledge** | Question answering strictly from indexed documents, with citations that name the document *version*, so an answer stays checkable after a policy is revised |
| **Workflows** | Multi-step runs with several agents — investigate an incident, act on an order. They run in the background and survive the browser being closed |
| **Approvals** | High-risk actions pause before anything changes, showing the approver the exact arguments that will execute |
| **Capabilities** | An administration screen where a tenant decides what the platform may do. Every control there can only take access away |

## Who it is for

Two audiences, and the codebase is written for both.

**As a product**, it is a working multi-tenant assistant with real authorization, an append-only
audit trail, tenant isolation enforced in the database, and rate limits that cost by consumption.

**As a reference**, it is an answer to "how should a production Angular + .NET agentic application
actually be structured?" The comments in the source explain *why* a decision was made, not what the
line does, and they name the bug that caused the decision where there was one. This documentation
does the same.

:::tip Start here
If you want to run it, go to [Running it locally](./getting-started.md). If you want to understand
it, read [Architecture](./architecture.md) and then [Authorization](./authorization.md) — that pair
explains most of the system.
:::

## What it deliberately is not

- **Not a framework.** There is no plugin system, no abstraction layer over model providers beyond
  what `Microsoft.Extensions.AI` already gives, and no configuration language. Capabilities are C#
  classes.
- **Not a prompt-engineering showcase.** The prompts are short and boring. The engineering is in
  the boundaries around them.
- **Not cloud-first.** It runs locally by default, because a platform you cannot run for free is a
  platform you cannot learn from.
