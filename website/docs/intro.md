---
id: intro
title: AI Workbench
sidebar_position: 1
slug: /
---

# 🏠 AI Workbench — Agentic AI Platform

<div class="in-one-line">
An AI assistant that can <strong>actually do things</strong> — look up an order, search your
documents, run a multi-step investigation — where <strong>every action it takes is one a person
was already allowed to take</strong>.
</div>

## The idea in one sentence

> The **AI** decides *what* capability it needs.
> The **application** decides *whether* it is allowed.
> **Deterministic code** decides *how* it happens.

The model never touches a database, a file, a credential, or the network directly. It asks for a
named capability; code that a human wrote decides the rest.

## The four layers

```mermaid
flowchart TD
    F["🖥️ Frontend<br/><small>Angular 22 — chat, knowledge, workflows</small>"]
    B["⚙️ Backend<br/><small>.NET 10 — APIs, authorization, business logic</small>"]
    A["✨ AI Layer<br/><small>Models, agents, tools, RAG, workflows</small>"]
    I["☁️ Infrastructure<br/><small>PostgreSQL, Qdrant, Redis, Ollama</small>"]
    F --> B --> A --> I
```

| Layer | Purpose |
|---|---|
| 🖥️ **Frontend** | Where a person asks, sees the answer, and approves what needs approving |
| ⚙️ **Backend** | APIs, identity, permissions, tenant isolation, audit |
| ✨ **AI Layer** | Model calls, tool calling, retrieval, agents, multi-step workflows |
| ☁️ **Infrastructure** | Data, vectors, cache, and the model runtime — all local and free by default |

## What it can do

<div class="cards">
<div class="card-tile"><div class="tile-title">💬 Chat with tools</div><p>Ask in plain language; the model calls real capabilities against real data.</p></div>
<div class="card-tile"><div class="tile-title">📚 Ask your documents</div><p>Retrieval with citations that name the document <em>and its version</em>.</p></div>
<div class="card-tile"><div class="tile-title">🔄 Multi-step workflows</div><p>Runs that take minutes, survive a restart, and report why they stopped.</p></div>
<div class="card-tile"><div class="tile-title">✅ Human approval</div><p>Dangerous actions pause and wait for a person. Nothing changes until they decide.</p></div>
<div class="card-tile"><div class="tile-title">🔐 Real authorization</div><p>13 permissions, 5 roles, enforced in the backend — never by the UI alone.</p></div>
<div class="card-tile"><div class="tile-title">🧩 MCP</div><p>The same capabilities, same rules, exposed to external AI clients.</p></div>
</div>

## Why it exists

Most AI demos fall down at the same place: the moment the assistant can *change* something, you
need an answer to "who allowed that?". This platform is an answer to that question.

| Concern | How it is handled |
|---|---|
| The model invents an action | It can only name capabilities from a fixed list |
| The model is tricked into a dangerous one | High-risk actions pause for a human regardless of who asked |
| A user sees another company's data | Tenant filter in the database, from a token claim |
| Nobody can explain what happened | Every call, allowed or refused, is in an append-only audit trail |
| It costs money to run | Runs locally and free on Ollama; cloud is a config change |

## Start here

<div class="cards">
<div class="card-tile"><div class="tile-title">🚀 <a href="/getting-started">Run it locally</a></div><p>One command. Under ten minutes, most of it downloading models.</p></div>
<div class="card-tile"><div class="tile-title">🏗️ <a href="/architecture">Architecture</a></div><p>30 seconds for the shape, then a deep dive if you want it.</p></div>
<div class="card-tile"><div class="tile-title">✨ <a href="/ai-platform">The AI platform</a></div><p>Every AI capability in the system, and what each one actually does.</p></div>
<div class="card-tile"><div class="tile-title">🔌 <a href="/api-reference">API reference</a></div><p>Endpoints, shapes, and the four status codes no handler declares.</p></div>
</div>

:::tip Reading this in an hour
[Architecture](/architecture) → [AI platform](/ai-platform) → [Authorization](/authorization) →
[Approvals](/approvals). That is the spine of the system; everything else is detail hanging off it.
:::

## Built with

**.NET 10** · **Angular 22** (zoneless, signals) · **Microsoft.Extensions.AI** · **Agent
Framework** · **Model Context Protocol** · **PostgreSQL** · **Qdrant** · **Redis** · **Ollama** ·
**Docker**

:::note Status
This is a working system, not a proposal. Where something is unfinished or a measurement is
uncertain, the page says so rather than implying otherwise.
:::
