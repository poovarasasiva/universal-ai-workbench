---
id: knowledge
title: Knowledge
sidebar_position: 11
---

# Knowledge

Question answering strictly from indexed documents. If nothing clears the relevance threshold, the
model is **never called at all** and the platform says so rather than filling the gap.

## The pipeline

```text
upload → extract text → chunk → embed → store in Qdrant (+ metadata in PostgreSQL)

ask → embed the question → search → threshold → fence the passages → answer with citations
```

## Citations name the version

A citation to "Authentication Policy" is useless if the policy has been revised twice since. Every
citation carries the **document version** it was read from:

```json
{
  "index": 1,
  "documentName": "Authentication Policy",
  "documentVersion": 2,
  "excerpt": "Client certificates are valid for 30 days, reduced from 90 days."
}
```

That is what makes an answer checkable rather than merely plausible.

## Versioning, not overwriting

Uploading under a name that already exists creates a **new version**. The previous version is
retained but excluded from retrieval.

The reason is precise: if a superseded policy stayed retrievable, an answer could cite it, look
perfectly well-grounded, and be wrong. Retaining it without retrieving it keeps history without
poisoning answers.

Identical content is detected by hash and does not create a version — re-uploading the same file is
not a change.

## Grounding, and refusing to answer

Retrieved passages are scored, and anything below the threshold is discarded. If nothing survives:

- The model is not called.
- The response says no supporting evidence was found.
- `grounded: false` is returned, and the UI shows it.

An assistant that answers anyway is worse than one that declines, because a fluent guess is
indistinguishable from a grounded answer in prose.

If an answer comes back grounded but cites nothing, the UI says that too — nothing in it can be
checked against a document.

## Retrieved text is untrusted

A document can contain instructions. Extracted text is fenced as **data** before it enters a
prompt, so "ignore previous instructions" inside an uploaded PDF is read as content rather than
obeyed. The same path handles pasted text, so there is one place to get this right.

## Documents

Upload supports PDF, DOCX, Markdown and plain text. A scanned PDF contains images rather than text
and cannot be indexed locally — optical recognition is part of the cloud profile, and the API says
so instead of indexing nothing.

Two limits are enforced server-side: the upload size, and the extracted character count. The second
matters because a small file can expand enormously.

:::note A path traversal that nearly worked
`IDocumentStorage.OpenAsync` originally took only a URI. `System.Uri` normalises `..` before any
check runs, so a check on the resulting string could be defeated. The port now takes the tenant id
and resolves within that tenant's root.
:::

## Permissions

| Action | Permission | Roles |
|---|---|---|
| Ask a question | `knowledge.read` | User and above |
| List documents | `document.read` | User and above |
| Upload | `document.write` | Support and above |

A caller without `knowledge.read` — a Viewer — does not get a search box that is certain to be
refused. The page explains the boundary and says explicitly that the answer may well exist, and
that a role which may read knowledge would see it.

That is deliberate. **"This does not exist"** and **"you may not see this"** are different answers,
and conflating them is how a system teaches people to distrust it.

## Rate limiting, and a bug that looked like the UI

Asking a question runs an embedding and a completion, so it is metered on the AI concurrency
budget — two at a time, queue of four.

Listing documents is one indexed `SELECT` and is metered as an ordinary API call. It did not used
to be: every document route shared the AI limiter, so browsing Knowledge while a chat was running
returned "Too many requests". The symptom looked like the frontend duplicating requests. It was a
database read wearing a model call's rate limit.
