---
id: api-reference
title: API reference
sidebar_position: 16
---

# API reference

The interactive reference is served by the API itself, generated from the code rather than written
alongside it. That is the only version that cannot drift.

```
http://localhost:5080/scalar/v1        the reference, with a working Authorize box
http://localhost:5080/openapi/v1.json  the raw OpenAPI 3.1 document
```

Both are **Development only**. In any other environment they are not mapped at all.

:::note They used to return 401
The reference was configured from the start but appeared to be missing, because the authorization
fallback policy requires an authenticated caller for anything that does not opt out — and a browser
opening the docs has no bearer token. Both endpoints now allow anonymous access, which is safe
precisely because they only exist in Development.
:::

## Getting a token

Every other endpoint needs one. `POST /api/dev/token` is the single anonymous route:

```bash
curl -X POST http://localhost:5080/api/dev/token \
  -H "Content-Type: application/json" \
  -d '{"tenantId":"acme","userId":"alice","roles":["Admin"]}'
```

```json
{
  "accessToken": "eyJhbGciOiJIUzI1NiIs…",
  "tokenType": "Bearer",
  "expiresInSeconds": 3600,
  "tenantId": "acme",
  "userId": "alice",
  "roles": ["Admin"],
  "permissions": ["order.read", "order.write", "admin.manage", "…"]
}
```

Paste the `accessToken` into the Authorize box in the reference and every endpoint becomes
callable from the page.

## What the document tells you

| | |
|---|---|
| Method, route, summary | From the endpoint definitions |
| Request and response schemas | Generated from the C# types |
| Required permission | In each summary; the model is described in [Authorization](./authorization.md) |
| Authentication | A bearer scheme applied document-wide, because the API defaults to closed |
| 401, 403, 429, 500 | Added to every operation by a transformer |

Those four status codes are worth a word. They come from middleware and the authorization
pipeline, not from any handler — so nothing in an endpoint's signature reveals them, and a client
written without knowing they exist will mishandle all four. They are documented centrally rather
than annotated on two dozen endpoints, which is the version that stays true.

## The shapes worth knowing before you start

### Failures are ProblemDetails

RFC 7807, every time:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4",
  "title": "Not permitted",
  "status": 403,
  "detail": "You may not query the knowledge base.",
  "code": "knowledge.read_denied",
  "correlationId": "90a0e81b3d51ba52da90ad21a6b19720"
}
```

**Match on `code`, never on `detail`.** The code is a contract; the message is written for people
and may be reworded. `correlationId` is the same id shown in the UI and written to the audit trail,
so one value connects a user's report, the logs and the database.

### Some operations are asynchronous

Starting a workflow returns **202 Accepted** with an id, because a multi-agent run takes minutes
and may pause for hours waiting for a person:

```http
POST /api/workflows
→ 202  { "workflowId": "01a09e9c-…", "status": "Pending" }

GET /api/workflows/01a09e9c-…
→ 200  { "status": "Running", "steps": [ … ] }
```

Poll the second. See [Workflows](./workflows.md) for the states and what each one means.

### Streaming is POST, not EventSource

`POST /api/chat/stream` returns server-sent events. It is a POST because `EventSource` cannot send
an `Authorization` header — which would mean either a token in a query string, where it lands in
every access log, or an unauthenticated endpoint that can call capabilities. Neither is acceptable,
so the client parses the stream from `fetch`.

## Endpoint groups

| Group | What it does | Permission |
|---|---|---|
| `/api/chat` | Ask a question, with capabilities available | `chat.use` |
| `/api/chat/stream` | The same, as server-sent events | `chat.use` |
| `/api/knowledge` | Index, search, and answer from documents | `knowledge.read`, `document.write` |
| `/api/documents` | Upload and list documents | `document.read`, `document.write` |
| `/api/workflows` | Start, list, inspect and cancel runs | `workflow.execute` |
| `/api/approvals` | The queue of paused high-risk actions | `highrisk.execute` |
| `/api/capabilities` | What the assistant can do, and tenant policy | `admin.manage` to change |
| `/api/audit` | The append-only record for one correlation id | `admin.manage` |
| `/api/dev/token` | Development tokens | anonymous |
| `/mcp` | Model Context Protocol, for external clients | per capability |

## Not yet in the document

Two things from a complete reference are missing, and saying so is better than implying otherwise:

- **Per-property descriptions.** These come from XML documentation comments flowing into the
  schema. Enabling that interacts with `TreatWarningsAsErrors`, so it is a deliberate change rather
  than a flag to flip.
- **Worked examples per endpoint.** The reference generates a request from the schema, which is
  usually enough, but a realistic example is better.
