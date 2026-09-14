---
id: knowledge
title: Knowledge & RAG
sidebar_position: 9
---

# 📚 Knowledge & RAG

<div class="in-one-line">
Question answering <strong>strictly from indexed documents</strong>. If nothing clears the
relevance threshold, the model is <strong>never called at all</strong>.
</div>

## The pipeline

```mermaid
flowchart LR
    subgraph Ingest
      U["📄 Upload"] --> E["Extract text"] --> C["Chunk"] --> EM["Embed"] --> Q["🗄️ Qdrant"]
    end
    subgraph Ask
      QU["❓ Question"] --> EM2["Embed"] --> S["Search"] --> TH{"Above<br/>threshold?"}
      TH -->|no| N["🚫 Say so.<br/>No model call"]
      TH -->|yes| F["Fence as data"] --> M["🧠 Model"] --> A["Answer + citations"]
    end
    Q --> S
```

## 🎯 Three honest grounding states

Not a boolean. A boolean cannot tell "we found nothing" apart from "we found things and the answer
ignored them".

```csharp
public enum Grounding { NoEvidence = 0, Uncited = 1, Cited = 2 }
```

| State | Means | UI shows |
|---|---|---|
| **Cited** | The answer points at specific passages | The citations |
| **Uncited** | Passages were found; the answer cites none | The passages **consulted**, labelled as such |
| **NoEvidence** | Nothing relevant was found | That no supporting evidence exists |

:::danger The rule this enforces
**Never solve a citation problem by forcing citations where there is no evidence.** A fake citation
is worse than an admission of ignorance, because it is *confidently* wrong and indistinguishable
from a real one in prose.
:::

## Citations name the version

A citation to "Authentication Policy" is useless if the policy has been revised twice since.

```json
{
  "index": 1,
  "documentName": "Authentication Policy",
  "documentVersion": 2,
  "excerpt": "Client certificates are valid for 30 days, reduced from 90 days."
}
```

**That is what makes an answer checkable rather than merely plausible.**

## Versioning, not overwriting

| Action | Result |
|---|---|
| Upload under an existing name | **New version.** The old one is retained but **excluded from retrieval** |
| Upload identical content | Detected by hash — no new version |

The reason is precise: if a superseded policy stayed retrievable, an answer could cite it, look
perfectly well-grounded, and be **wrong**. Retaining it without retrieving it keeps history without
poisoning answers.

## 🛡️ Retrieved text is untrusted

A document can contain instructions. Extracted text is **fenced as data** before it enters a
prompt, so *"ignore previous instructions"* inside an uploaded PDF is read as content rather than
obeyed. The same path handles pasted text, so there is one place to get this right.

## Documents

| | |
|---|---|
| Supported | PDF, DOCX, Markdown, plain text |
| Not supported | **Scanned PDFs** — images, not text. OCR is part of the cloud profile, and the API says so instead of indexing nothing |
| Limits | Upload size **and** extracted character count — a small file can expand enormously |

:::note A path traversal that nearly worked
`IDocumentStorage.OpenAsync` originally took only a URI. `System.Uri` **normalises `..` before any
check runs**, so a check on the resulting string could be defeated. The port now takes the tenant
id and resolves within that tenant's root.
:::

## Permissions

| Action | Permission | Roles |
|---|---|---|
| Ask a question | `knowledge.read` | User and above |
| List documents | `document.read` | Support and above |
| Upload | `document.write` | Analyst and above |

A Viewer does not get a search box that is certain to be refused. The page explains the boundary and
says explicitly that **the answer may well exist**, and that a role which may read knowledge would
see it.

<details>
<summary><strong>Rate limiting, and a bug that looked like the UI</strong></summary>

Asking a question runs an embedding **and** a completion, so it is metered on the AI concurrency
budget — two at a time, queue of four.

Listing documents is one indexed `SELECT`, metered as an ordinary API call. It did not used to be:
every document route shared the AI limiter, so browsing Knowledge while a chat ran returned **"Too
many requests"**.

The symptom looked like the frontend duplicating requests. It was **a database read wearing a model
call's rate limit**.

</details>

<details>
<summary><strong>Measured, not assumed: the relevance threshold is permissive</strong></summary>

Asked a deliberately nonsensical question, retrieval still returns five passages above the
threshold. The answer declines correctly — but it declines because the *model* found nothing
useful, not because retrieval rejected the passages.

This is **reported rather than quietly changed**: tightening the threshold trades false answers
against missed ones, and that is a deliberate decision, not a tuning detail to slip into a
refactor.

</details>
