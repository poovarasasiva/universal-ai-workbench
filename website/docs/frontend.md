---
id: frontend
title: Frontend
sidebar_position: 4
---

# Frontend

Angular 22, zoneless, standalone components, signals throughout. No component library — the design
system is about 700 lines of CSS built on design tokens.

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
│   ├── api.types.ts           the response contract, mirrored
│   └── ui/                    icon, badge, empty-state, page-header, back-link
│
├── features/                  one folder per screen
│   ├── auth/                  sign-in
│   ├── chat/                  page, status indicator, activity trail, stage mapper
│   ├── knowledge/             page, document upload
│   ├── workflows/             page, run list, run detail, status map
│   ├── approvals/             page
│   └── capabilities/          page, risk indicator, risk map
│
├── layout/                    shell chrome: brand, navigation, theme toggle
└── styles.css                 tokens and the design system
```

The rule: **`core` may not import from `features`.** A feature may use anything in `core` or
`layout`. Nothing in `features` imports from another feature, with one deliberate exception —
Approvals uses the capabilities risk indicator, because risk must look identical in both places.

## Modern Angular, where it earns its place

Used because it is better here, not because it is new.

| Feature | Where, and why |
|---|---|
| **Signals** | All component state. `computed` for anything derived, so it recalculates only when its inputs change |
| **Zoneless** | No zone.js. Change detection runs when a signal changes, not after every timer and XHR |
| **Standalone + lazy routes** | Every screen is its own chunk. The chat screen does not carry the workflow polling code |
| **Functional guards** | `signedIn` / `signedOut` — no class, no provider |
| **Functional interceptor** | One function that attaches the token and handles 401 |
| **`input()` / `output()` / `viewChild()`** | Signal-based component API throughout |
| **Typed reactive forms** | Sign-in, with `nonNullable` so controls are not `string \| null` forever |
| **`afterRenderEffect`** | The chat auto-scroll, which must run after the DOM it scrolls exists |
| **OnPush** | Every component. With signals this is close to free |

### Not used, deliberately

**`@defer`** — every screen is already a lazy route, so the granularity that matters is handled.
Adding deferred blocks inside a page would buy a few kilobytes and cost clarity.

**A state management library** — there is no shared mutable state beyond the session and the chat
thread, and both are small signal-based services. NgRx here would be ceremony.

## Two performance decisions worth copying

### Streaming does not rewrite the conversation

The obvious implementation appends each token to the message in the thread. That rewrote the whole
message array per token, so the chat got measurably slower the longer the conversation grew.

The in-flight answer now lives in its own signal, and appends are coalesced to **one update per
animation frame** — the model emits faster than the screen can show. Measured: a 297-character
answer streaming into a four-turn thread produced 45 DOM mutations in total, including the status
indicator and activity trail.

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

The buffer is committed in a `finally`, so a cancelled or failed turn keeps the text that had
already arrived.

### One scrolling region

The body does not scroll; the content column does. A chat screen where both scroll produces two
scrollbars, which is the usual sign that an application was laid out as a document.

Two details make it work: the transcript needs `min-height: 0` or the flex child refuses to shrink
and pushes the composer off-screen, and the top bar's height is reserved with **padding on the
shell, not a margin on the content** — a top margin on a first child collapses out onto the body
and adds phantom overflow.

## Talking to the API

All HTTP lives in `workbench.api.ts`. Components inject it and never build a URL.

`api.types.ts` mirrors the response contract by hand. Generating it from OpenAPI was considered and
rejected: the contract is small, the hand-written version carries comments explaining what each
field means, and a generated file would be regenerated over those comments.

## The session

See [Authentication](./authentication.md) for the full lifecycle. Two things that are easy to get
wrong and were:

**Signing out must navigate.** Clearing the token hides the shell, but Angular runs guards on
navigation — not when state changes. Without an explicit navigation the router stays on the
protected route with the component alive and its polling running.

**Root-provided state outlives the session.** `Conversation` is `providedIn: 'root'` so the thread
survives visiting Knowledge. That also means signing in as a different tenant showed the previous
tenant's transcript. It is now keyed to tenant/user and discarded when that changes.

## Theming

Two layers of tokens, and components may only use the second:

```css
/* PALETTE - raw colour. Never used in a component. */
--b400: #0052cc;

/* SEMANTIC - what a colour is FOR. Used everywhere. */
--accent: var(--b400);
--surface-raised: var(--n0);
--text-subtle: var(--n300);
```

Dark mode redefines about forty semantic values and nothing else. No `.dark` variants, no
duplicated rules, no component that knows which theme it is in.

Dark is not an inversion. Shadow does almost nothing on a dark ground, so elevation is carried by
surfaces getting *lighter* as they come forward — the opposite of the light theme's instinct.

Theme resolution has **three states**: light, dark, and follow-the-system. Collapsing that into a
boolean is why so many applications appear to forget the setting, or override a deliberate choice
when the OS flips at sunset.

## Icons

From [Lucide](https://lucide.dev), imported by name so only the icons used reach the bundle. The
application keeps its own vocabulary:

```ts
const ICONS = {
  knowledge: BookOpen,
  capability: Zap,
  guardrail: Shield,
  // …
} satisfies Record<string, IconNode>;
```

Templates ask for `name="knowledge"`, never `name="book-open"`. Changing the glyph for a concept is
one line, and two screens cannot drift into using different pictures for the same thing. A typo is
a compile error rather than a blank square.

The SVG is built with `createElementNS` from Lucide's data rather than assembled as an HTML string,
which is what let the sanitizer bypass the old hand-drawn set needed be deleted.
