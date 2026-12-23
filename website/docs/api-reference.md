---
id: api-reference
title: API reference
sidebar_position: 21
---

# 🔌 API reference

<div class="in-one-line">
The interactive reference is served <strong>by the API itself</strong>, generated from the code
rather than written alongside it. That is the only version that cannot drift.
</div>

| | URL |
|---|---|
| 📖 Interactive reference, with a working Authorize box | `http://localhost:5080/scalar/v1` |
| 📄 Raw OpenAPI 3.1 document | `http://localhost:5080/openapi/v1.json` |

Both are **Development only**. In any other environment they are not mapped at all.

:::note They used to return 401
The reference was configured from the start but appeared to be missing, because the authorization
**fallback policy** requires an authenticated caller for anything that does not opt out — and a
browser opening the docs has no bearer token. Both now allow anonymous access, which is safe
precisely because they only exist in Development.
:::

## 1️⃣ Get a token

`POST /api/dev/token` is the single anonymous route.

```bash
curl -X POST http://localhost:5080/api/dev/token \
  -H "Content-Type: application/json" \
  -d '{"tenantId":"acme","userId":"alice","roles":["Admin"]}'
```

<details>
<summary><strong>Response</strong></summary>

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

It lists the **permissions**, because a role name alone does not tell you what a token can do.

</details>

Paste `accessToken` into the Authorize box and every endpoint becomes callable from the page.

## 2️⃣ The endpoints

```text
🔐 Auth
└── POST   /api/dev/token              anonymous (Development only)

💬 Chat
├── POST   /api/chat                   ask, with capabilities available
└── POST   /api/chat/stream            the same, as server-sent events

📚 Knowledge
├── POST   /api/knowledge/ask          answer from documents, with citations
├── POST   /api/knowledge/search       retrieve passages without answering
└── POST   /api/knowledge/index        index text directly

📄 Documents
├── GET    /api/documents              list
├── POST   /api/documents              upload
├── GET    /api/documents/{id}         one document
└── GET    /api/documents/{id}/versions

🔄 Workflows
├── GET    /api/workflows              list runs
├── POST   /api/workflows              start a run → 202
├── GET    /api/workflows/{id}         poll a run
├── POST   /api/workflows/{id}/cancel
├── POST   /api/workflows/{id}/approve
└── POST   /api/workflows/{id}/reject

✅ Approvals
└── GET    /api/approvals              the queue — needs highrisk.execute

🔧 Capabilities
├── GET    /api/capabilities           what the assistant can do
├── GET    /api/capabilities/policies  who can use what, any signed-in user
└── PUT    /api/capabilities/{name}    tenant policy — admin.manage

📋 Audit
└── GET    /api/audit                  by correlation id — admin.manage

🧩 MCP
└── /mcp                               Model Context Protocol, per capability
```

| Group | Permission |
|---|---|
| `/api/chat` | any authenticated caller |
| `/api/knowledge` | `knowledge.read`, `document.write` to index |
| `/api/documents` | `document.read` / `document.write` |
| `/api/workflows` | `workflow.execute` |
| `/api/approvals` | `highrisk.execute` |
| `/api/capabilities` | `admin.manage` to change |
| `/api/audit` | `admin.manage` |

## 3️⃣ Shapes worth knowing before you start

<details>
<summary><strong>Failures are ProblemDetails — match on <code>code</code>, never <code>detail</code></strong></summary>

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

**The code is a contract; the message is written for people and may be reworded.**

`correlationId` is the same id shown in the UI and written to the audit trail, so one value connects
a user's report, the logs and the database.

</details>

<details>
<summary><strong>Some operations are asynchronous</strong></summary>

Starting a workflow returns **202 Accepted**, because a run takes minutes and may pause for hours.

```http
POST /api/workflows
→ 202  { "workflowId": "01a09e9c-…", "status": "Pending" }

GET /api/workflows/01a09e9c-…
→ 200  { "status": "Running", "steps": [ … ] }
```

Poll the second. See [Workflows](./workflows.md) for the states.

</details>

<details>
<summary><strong>Streaming is POST, not EventSource</strong></summary>

`POST /api/chat/stream` returns server-sent events. It is a POST because **`EventSource` cannot
send an `Authorization` header** — which would mean either a token in a query string, where it
lands in every access log, or an unauthenticated endpoint that can call capabilities.

Neither is acceptable, so the client parses the stream from `fetch`.

</details>

## 4️⃣ Four status codes no handler declares

| Code | From |
|---|---|
| **401** | Missing or invalid token |
| **403** | Authenticated, but lacks the permission |
| **429** | Rate limit or token quota |
| **500** | Unhandled fault |

These come from middleware and the authorization pipeline, **not from any handler** — so nothing in
an endpoint's signature reveals them, and a client written without knowing they exist will
mishandle all four.

They are added to every operation by a transformer: documented centrally rather than annotated on
two dozen endpoints, which is the version that stays true.

## ⚠️ Not yet in the document

Saying so is better than implying otherwise.

- **Per-property descriptions.** These come from XML doc comments flowing into the schema. Enabling
  that interacts with `TreatWarningsAsErrors`, so it is a deliberate change rather than a flag to
  flip.
- **Worked examples per endpoint.** The reference generates a request from the schema, which is
  usually enough, but a realistic example is better.
