---
id: frontend
title: Frontend
sidebar_position: 4
---

# 🖥️ Frontend

<div class="in-one-line">
<strong>Angular 22 · Standalone · Zoneless · Signals</strong> — no component library, with a design
system of design tokens in about 700 lines of CSS.
</div>

<div class="tech-row">
<span class="tech">🅰️ Angular 22</span>
<span class="tech">🧩 Standalone</span>
<span class="tech">⚡ Zoneless</span>
<span class="tech">📡 Signals</span>
<span class="tech">🌊 Streaming</span>
<span class="tech">🎨 Design tokens</span>
</div>

| Decision | Why, in one line |
|---|---|
| **Angular 22** | Current framework, and the signal APIs this design depends on |
| **Standalone** | No NgModules — every screen is its own lazy chunk |
| **Zoneless** | Change detection runs when a signal changes, not after every timer and XHR |
| **Signals** | State that recalculates only when its inputs change |
| **Streaming** | Answers appear as they are produced, not after a long wait |
| **Design tokens** | One place to change a colour, and a dark theme with no duplicated rules |

## The application

<div class="cards">
<div class="card-tile"><div class="tile-title">🔐 Sign in</div><p>Choose tenant, user and role. The role genuinely changes what the application can do.</p></div>
<div class="card-tile"><div class="tile-title">💬 Chat</div><p>Streaming answers, plus a trail showing which capabilities actually ran.</p></div>
<div class="card-tile"><div class="tile-title">📚 Knowledge</div><p>Ask your documents, upload new ones, see versions and citations.</p></div>
<div class="card-tile"><div class="tile-title">🔄 Workflows</div><p>Start runs, watch their steps, see why one stopped.</p></div>
<div class="card-tile"><div class="tile-title">✅ Approvals</div><p>The high-risk queue, with the exact arguments awaiting a decision.</p></div>
<div class="card-tile"><div class="tile-title">🔧 Capabilities</div><p>What the assistant may do, per tenant. Changes take effect immediately.</p></div>
<div class="card-tile"><div class="tile-title">📊 Usage</div><p>Tokens, spend and audited activity against your limits.</p></div>
</div>

![The usage dashboard](/img/screens/usage.png)

### How it works

Every screen has an **i** button beside its title. It plays a short animated walkthrough of that
screen, and stays still when motion is turned off.

![The animated walkthrough for Capabilities](/img/screens/how-it-works.png)

## 🔐 Session lifecycle

```text
👤 Sign in
    ↓
🎫 Session created        — token + absolute expiry recorded
    ↓
💾 Stored in sessionStorage  (per tab)
    ↓
🔌 API requests            — interceptor attaches the bearer token
    ↓
✅ Token validated         — server is always the authority
    ↓
⏰ Session expires         — signs itself out at the boundary
    ↓
🚪 Sign out / re-authenticate
```

→ [Authentication](./authentication.md) for the full detail.

## ⚡ Performance decisions

### Streaming

**Decision:** stream the answer incrementally, and keep the in-flight text out of the conversation
array.

**Why:** users see progress immediately instead of waiting for a whole response — and appending
each token *into the thread* rewrote the entire message array per token, so chat got measurably
slower the longer the conversation grew.

**How it flows:**

```text
👤 User asks
    ↓
🧠 Model starts generating
    ↓
🌊 Tokens arrive faster than the screen can paint
    ↓
🖼️ Coalesced to one update per animation frame
    ↓
💬 UI updates progressively
```

**Measured:** a 297-character answer streaming into a four-turn thread produced **45 DOM mutations
in total**, including the status indicator and activity trail.

<details>
<summary><strong>The implementation</strong></summary>

```ts
private appendToken(token: string): void {
  this.buffer += token;

  if (this.frame !== undefined) {
    return;                       // a flush is already scheduled for this frame
  }

  this.frame = requestAnimationFrame(() => {
    this.frame = undefined;
    this.flushTokens();
  });
}
```

The buffer is committed in a `finally`, so a **cancelled or failed** turn keeps the text that had
already arrived on screen. Committing only on success silently discarded a half-answer the user was
already reading.

</details>

### One scrolling region

**Decision:** the page body does not scroll; the content column does.

**Why:** it keeps chat rendering predictable and avoids nested scrolling — two scrollbars is the
usual sign an application was laid out as a document rather than an app.

<details>
<summary><strong>The two details that make it work</strong></summary>

- The transcript needs `min-height: 0`, or the flex child refuses to shrink and pushes the composer
  off-screen.
- The top bar's height is reserved with **padding on the shell, not a margin on the content** — a
  top margin on a first child collapses out onto the body and adds phantom overflow.

</details>

## 🎨 Theming

Two layers of tokens, and components may only use the second.

```css
/* PALETTE — raw colour. Never used in a component. */
--b400: #0052cc;

/* SEMANTIC — what a colour is FOR. Used everywhere. */
--accent: var(--b400);
--surface-raised: var(--n0);
--text-subtle: var(--n300);
```

### The palette

<div class="swatches">
<div class="swatch"><div class="chip" style={{background:'#0052cc'}}></div><div class="meta"><b>Accent</b><code>--b400 · #0052cc</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#0065ff'}}></div><div class="meta"><b>Focus</b><code>--b300 · #0065ff</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#ffffff', border:'1px solid #dfe1e6'}}></div><div class="meta"><b>Surface</b><code>--n0 · #ffffff</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#f4f5f7'}}></div><div class="meta"><b>Sunken</b><code>--n20 · #f4f5f7</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#dfe1e6'}}></div><div class="meta"><b>Border</b><code>--n40 · #dfe1e6</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#172b4d'}}></div><div class="meta"><b>Text</b><code>--n800 · #172b4d</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#5e6c84'}}></div><div class="meta"><b>Text subtle</b><code>--n300 · #5e6c84</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#00875a'}}></div><div class="meta"><b>Success</b><code>--g400 · #00875a</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#ff8b00'}}></div><div class="meta"><b>Warning</b><code>--y400 · #ff8b00</code></div></div>
<div class="swatch"><div class="chip" style={{background:'#ff5630'}}></div><div class="meta"><b>Error</b><code>--r400 · #ff5630</code></div></div>
</div>

### Dark mode

> **Dark mode is a semantic theme, not a colour inversion.**

Dark redefines about **40 semantic values** and nothing else. No `.dark` variants, no duplicated
rules, no component that knows which theme it is in.

**Shadow does almost nothing on a dark ground**, so elevation is carried by surfaces getting
*lighter* as they come forward — the opposite of the light theme's instinct.

### Three theme states, not a boolean

| State | Meaning |
|---|---|
| ☀️ **Light** | Explicit light theme — wins even if the OS is dark |
| 🌙 **Dark** | Explicit dark theme — wins even if the OS is light |
| 💻 **System** | Follow the operating-system preference |

Collapsing this into a boolean is why so many applications appear to forget the setting, or override
a deliberate choice when the OS flips at sunset.

## 🔣 Icons

**Why:** one vocabulary, so two screens cannot drift into different pictures for the same thing.

```ts
const ICONS = {
  knowledge: BookOpen,
  capability: Zap,
  guardrail: Shield,
} satisfies Record<string, IconNode>;
```

Templates ask for `name="knowledge"`, never `name="book-open"`. Changing the glyph for a concept is
one line, and a typo is a **compile error** rather than a blank square.

## 🔗 Typed API contracts

> **Typed API contracts keep the frontend and backend aligned.**

Every HTTP call lives in `workbench.api.ts`; components inject it and never build a URL. The
response types are defined explicitly in `api.types.ts`, so the UI stays predictable and strongly
typed.

<details>
<summary><strong>Why the types are hand-written rather than generated</strong></summary>

Generating them from OpenAPI was considered and rejected: the contract is small, the hand-written
version carries comments explaining what each field *means*, and a generated file would be
regenerated straight over those comments.

</details>

## Deep dive

<details>
<summary><strong>Project layout, and the one import rule</strong></summary>

```text
src/app/
├── core/          session, guards, interceptors, API client, connectivity
├── shared/        reusable UI (modal, select, tooltip...) and the walkthrough content
├── features/      one folder per screen
├── layout/        shell chrome: brand, top bar, sidebar, profile menu, offline screen
└── styles.css     tokens and the design system
```

**`core` may not import from `features`.** Nothing in `features` imports another feature, with one
deliberate exception — Approvals uses the capabilities risk indicator, because risk must look
identical in both places.

</details>

<details>
<summary><strong>Where each modern Angular feature earns its place</strong></summary>

| Feature | Where, and why |
|---|---|
| **Signals** | All component state. `computed` for anything derived |
| **Zoneless** | No zone.js |
| **Standalone + lazy routes** | Every screen is its own chunk |
| **Functional guards** | `signedIn` / `signedOut` — no class, no provider |
| **Functional interceptor** | One function: token + 401 |
| **`input()` / `output()` / `viewChild()`** | Signal-based component API |
| **Typed reactive forms** | `nonNullable`, so controls are not `string \| null` forever |
| **`afterRenderEffect`** | Chat auto-scroll — must run after the DOM it scrolls exists |
| **OnPush** | Every component. With signals this is close to free |

**Deliberately not used:** `@defer` (every screen is already a lazy route) and a state management
library (no shared mutable state beyond session and the chat thread).

</details>
