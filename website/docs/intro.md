---
id: intro
title: AI Workbench
sidebar_position: 1
slug: /
---

# 🏠 AI Workbench — Agentic AI Platform

<div class="in-one-line">
<strong>One platform connecting users, models, agents, tools, knowledge and workflows</strong> —
where every action the AI takes is one a person was already allowed to take.
</div>

## What you can do with it

<div class="cards">
<div class="card-tile"><div class="tile-title">💬 Chat with tools</div><p>Ask questions in plain language and let AI perform real actions against your business data.</p></div>
<div class="card-tile"><div class="tile-title">📚 AI knowledge</div><p>Ask questions and generate insights from your documents, with citations you can check.</p></div>
<div class="card-tile"><div class="tile-title">🔄 Multi-step workflows</div><p>Execute complex tasks across multiple steps, agents and systems.</p></div>
<div class="card-tile"><div class="tile-title">👤 Human approval</div><p>Pause sensitive actions for human review before anything changes.</p></div>
<div class="card-tile"><div class="tile-title">🔑 Real authorization</div><p>14 permissions across 5 roles, enforced in the backend — never by the UI alone.</p></div>
<div class="card-tile"><div class="tile-title">🔌 MCP</div><p>Connect external AI clients to the same capabilities, under the same rules.</p></div>
</div>

![The chat screen](/img/screens/chat.png)

## The idea in one sentence

> The **AI** decides *what* capability it needs.
> The **application** decides *whether* it is allowed.
> **Deterministic code** decides *how* it happens.

The model never touches a database, a file, a credential or the network. It asks for a named
capability; code that a human wrote decides the rest.

## The four layers

<div class="layers">
<div class="layer">
  <div class="layer-name">🖥️ Experience</div>
  <div class="layer-bits">Angular 22 · Chat · Knowledge · Workflows · Admin</div>
</div>
<div class="layer-arrow">↓</div>
<div class="layer">
  <div class="layer-name">⚙️ Platform</div>
  <div class="layer-bits">APIs · Identity · Permissions · Tenancy · Audit</div>
</div>
<div class="layer-arrow">↓</div>
<div class="layer">
  <div class="layer-name">✨ AI &amp; Agents</div>
  <div class="layer-bits">Models · Agents · Tools · RAG · Workflows · Guardrails</div>
</div>
<div class="layer-arrow">↓</div>
<div class="layer">
  <div class="layer-name">☁️ Infrastructure</div>
  <div class="layer-bits">PostgreSQL · Qdrant · Redis · Ollama · Docker</div>
</div>
</div>

| Layer | Purpose |
|---|---|
| 🖥️ **Experience** | Where a person asks, sees the answer, and approves what needs approving |
| ⚙️ **Platform** | Who you are, what you may do, whose data you may touch, and what happened |
| ✨ **AI & Agents** | Model calls, tool calling, retrieval, agents, multi-step runs |
| ☁️ **Infrastructure** | Data, vectors, cache and the model runtime — local and free by default |

## Why it exists

Most AI demos fall down at the same place: the moment the assistant can *change* something, you
need an answer to **"who allowed that?"**

| Concern | How AI Workbench handles it | Example |
|---|---|---|
| **Model choice** | Provider and model are configuration | Switch from a local model to Azure OpenAI without touching business logic |
| **AI safety** | Guardrails, permissions and risk levels | An injected instruction cannot grant the model a permission |
| **Complex tasks** | Agents and workflows | Investigate an incident across several systems and summarise it |
| **Sensitive actions** | Human approval | A cancellation waits for a named person to agree |
| **Data separation** | Tenant filter applied in the database | One company's assistant never sees another's records |
| **Explainability** | Append-only audit of every call | "Why did it do that?" answered from one correlation id |
| **Cost** | Runs locally and free | No API key needed to run the whole platform |

## Choose your path

<div class="cards">
<div class="card-tile"><div class="tile-title">🚀 <a href="/getting-started">Run it locally</a></div><p><b>Everyone.</b> One command. Under ten minutes, mostly downloading models.</p></div>
<div class="card-tile"><div class="tile-title">🏗️ <a href="/architecture">Architecture</a></div><p><b>Architects.</b> The shape in 30 seconds, then the trade-offs behind it.</p></div>
<div class="card-tile"><div class="tile-title">✨ <a href="/ai-platform">AI platform</a></div><p><b>AI engineers.</b> Every AI capability, and what each one actually does here.</p></div>
<div class="card-tile"><div class="tile-title">🔑 <a href="/authorization">Authorization</a></div><p><b>Security reviewers.</b> The three gates every action passes.</p></div>
<div class="card-tile"><div class="tile-title">🔌 <a href="/api-reference">API reference</a></div><p><b>Integrators.</b> Endpoints, shapes, and the codes no handler declares.</p></div>
<div class="card-tile"><div class="tile-title">🧪 <a href="/testing">Testing</a></div><p><b>New team members.</b> What is verified, and how it is proven.</p></div>
</div>

:::tip The one-hour path
[Architecture](/architecture) → [AI platform](/ai-platform) → [Authorization](/authorization) →
[Approvals](/approvals). That is the spine of the system; everything else hangs off it.
:::

## Built with

<div class="tech-row">
<span class="tech">🅰️ Angular 22</span>
<span class="tech">🟣 .NET 10</span>
<span class="tech">✨ Microsoft.Extensions.AI</span>
<span class="tech">🤖 Agent Framework</span>
<span class="tech">🧩 MCP</span>
<span class="tech">🐘 PostgreSQL</span>
<span class="tech">🧮 Qdrant</span>
<span class="tech">⚡ Redis</span>
<span class="tech">🦙 Ollama</span>
<span class="tech">🐳 Docker</span>
<span class="tech">🐙 GitHub Actions</span>
</div>

:::note Status
This is a working system, not a proposal. Where something is unfinished or a measurement is
uncertain, the page says so rather than implying otherwise.
:::
