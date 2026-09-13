# Universal AI Workbench UI

Angular 22, standalone components, signals. No state library, no component framework, one
stylesheet — the spec asks for a clean, simple UI, and eight screens of forms, lists and a
timeline do not need more than that.

## Run

```bash
cd frontend
npm install
npm start        # http://localhost:4200
```

The API must be running on `http://localhost:5080` (`./scripts/restart-api.ps1`). The dev server
proxies `/api`, `/health` and `/mcp` to it, so the browser makes same-origin requests and CORS is
only a fallback.

## Sign in

Tokens come from the local development issuer, which runs the same authentication pipeline an
Entra ID deployment uses — only the issuer differs, and the endpoint does not exist outside the
Development environment.

The sign-in form exposes tenant, user and role because that is the most useful thing this UI can
offer while building:

- Sign in as **acme**, index a document, then sign in as **contoso** and run the same knowledge
  search. The second tenant sees nothing of the first one's.
- Sign in as **Analyst** and open Approvals. You may *request* a high-risk action but not
  authorise one; the page says so rather than showing an empty queue.

## Screens

| Screen | What it is for |
|---|---|
| Chat | The assistant, plus **which capabilities actually ran** |
| Knowledge | Grounded answers with citations, including document version |
| Workflows | Start a run; runs continue after you navigate away |
| Workflow detail | Step timeline, polled; capability calls once terminal |
| Approvals | The exact arguments that will execute, and approve or reject |
| Capabilities | What this caller may invoke, and how a call is authorised |

## Two design choices worth knowing

**Chat shows the tool calls.** They are read from the audit trail after each answer, scoped to its
correlation id — the system's own record of what executed, not something inferred from the prose.
An answer about business data with no tool call behind it was produced by the model rather than by
your data, and there is no way to tell those apart from the text: both read fluently.

**Approvals show arguments, not a summary.** An approver should never have to trust a description
of what is about to happen. The approval is bound to those exact arguments by hash, so approving
one cannot authorise another.

Neither screen shows model reasoning. The API response contract excludes it, so there is nothing
here to render.

## What was removed from the scaffold

The Angular CLI adds a vitest/jsdom/canvas test stack that trips a known npm peer-resolution bug
on this toolchain. It was removed rather than worked around: the behaviour worth testing lives
behind the API and is covered there, and a browser test runner for six screens of forms would cost
more than it returns.
