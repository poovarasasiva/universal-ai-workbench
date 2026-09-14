---
id: frontend
title: Frontend
sidebar_position: 4
---

# 🖥️ Frontend

<div class="in-one-line">
<strong>Angular 22</strong> — zoneless, standalone, signals throughout. No component library: the
design system is ~700 lines of CSS on design tokens.
</div>

## The application

```text
🖥️ Application
├── 🔐 Sign in
├── 💬 Chat            — streaming answers + the capability trail
├── 📚 Knowledge       — ask documents, upload, versions
├── 🔄 Workflows       — run list and run detail
├── ✅ Approvals       — the high-risk queue
└── 🔧 Capabilities    — what the assistant may do, per tenant
```

## Layout

```text
src/app/
├── core/                      things every feature needs
│   ├── session.ts             the signed-in identity, and its lifetime
│   ├── auth.guard.ts          functional route guards
│   ├── auth.interceptor.ts    attaches the bearer token, handles 401
│   ├── chunk-recovery.ts      recovers from a stale lazy chunk after a deploy
│   ├── conversation.ts        the chat thread, shared across navigation
│   ├── chat-stream.ts         reads the SSE stream
│   ├── workbench.api.ts       every HTTP call, in one place
│   ├── problem.ts             refusal vs fault vs unreachable
│   └── ui/                    icon, badge, empty-state, page-header, back-link
├── features/                  one folder per screen
├── layout/                    shell chrome: brand, navigation, theme toggle
└── styles.css                 tokens and the design system
```

**The rule: `core` may not import from `features`.** Nothing in `features` imports another feature,
with one deliberate exception — Approvals uses the capabilities risk indicator, because risk must
look identical in both places.

## Modern Angular, where it earns its place

| Feature | Where, and why |
|---|---|
| **Signals** | All component state. `computed` for anything derived |
| **Zoneless** | No zone.js. Change detection runs when a signal changes, not after every timer and XHR |
| **Standalone + lazy routes** | Every screen is its own chunk |
| **Functional guards** | `signedIn` / `signedOut` — no class, no provider |
| **Functional interceptor** | One function: token + 401 |
| **`input()` / `output()` / `viewChild()`** | Signal-based component API throughout |
| **Typed reactive forms** | `nonNullable`, so controls are not `string \| null` forever |
| **`afterRenderEffect`** | Chat auto-scroll — must run after the DOM it scrolls exists |
| **OnPush** | Every component. With signals this is close to free |

<details>
<summary><strong>Deliberately not used</strong></summary>

**`@defer`** — every screen is already a lazy route, so the granularity that matters is handled.
Deferred blocks inside a page would buy a few kilobytes and cost clarity.

**A state management library** — there is no shared mutable state beyond the session and the chat
thread, both small signal-based services. NgRx here would be ceremony.

</details>

## ⚡ Two performance decisions worth copying

<details>
<summary><strong>1. Streaming does not rewrite the conversation</strong></summary>

The obvious implementation appends each token to the message in the thread. That rewrote the whole
message array **per token**, so chat got measurably slower the longer the conversation grew.

The in-flight answer now lives in its own signal, and appends coalesce to **one update per
animation frame** — the model emits faster than the screen can show.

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

**Measured:** a 297-character answer streaming into a four-turn thread produced **45 DOM mutations
in total**, including the status indicator and activity trail.

The buffer is committed in a `finally`, so a cancelled or failed turn keeps text that had already
arrived.

</details>

<details>
<summary><strong>2. One scrolling region</strong></summary>

The body does not scroll; the content column does. Two scrollbars is the usual sign an application
was laid out as a document.

Two details make it work:

- The transcript needs `min-height: 0`, or the flex child refuses to shrink and pushes the composer
  off-screen.
- The top bar's height is reserved with **padding on the shell, not a margin on the content** — a
  top margin on a first child collapses out onto the body and adds phantom overflow.

</details>

## 🎨 Theming

Two layers of tokens; components may only use the second:

```css
/* PALETTE - raw colour. Never used in a component. */
--b400: #0052cc;

/* SEMANTIC - what a colour is FOR. Used everywhere. */
--accent: var(--b400);
--surface-raised: var(--n0);
--text-subtle: var(--n300);
```

Dark mode redefines ~40 semantic values and nothing else. No `.dark` variants, no duplicated rules,
no component that knows which theme it is in.

| | |
|---|---|
| **Dark is not an inversion** | Shadow does almost nothing on a dark ground, so elevation is carried by surfaces getting *lighter* as they come forward |
| **Three states, not a boolean** | light, dark, **follow-the-system**. Collapsing that is why so many apps appear to forget the setting, or override a deliberate choice when the OS flips at sunset |

## 🔣 Icons

From [Lucide](https://lucide.dev), imported by name so only used icons reach the bundle. The
application keeps **its own vocabulary**:

```ts
const ICONS = {
  knowledge: BookOpen,
  capability: Zap,
  guardrail: Shield,
} satisfies Record<string, IconNode>;
```

Templates ask for `name="knowledge"`, never `name="book-open"`. Changing the glyph for a concept is
one line, two screens cannot drift into different pictures for the same thing, and a typo is a
**compile error** rather than a blank square.

<details>
<summary><strong>Talking to the API, and why the types are hand-written</strong></summary>

All HTTP lives in `workbench.api.ts`. Components inject it and never build a URL.

`api.types.ts` mirrors the response contract **by hand**. Generating it from OpenAPI was considered
and rejected: the contract is small, the hand-written version carries comments explaining what each
field means, and a generated file would be regenerated over those comments.

</details>

→ [Authentication](./authentication.md) for the session lifecycle.
