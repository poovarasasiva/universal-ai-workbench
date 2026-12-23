---
id: knowledge
title: Knowledge & RAG
sidebar_position: 9
---

# 📚 Knowledge & RAG

<div class="in-one-line">
<strong>Ask questions and generate insights from your documents</strong> — answered strictly from
what was indexed, with citations you can check.
</div>

<div class="takeaways">
<div class="takeaways-title">Key takeaways</div>
<ol>
<li><b>Answers come from your documents</b>, not the model's memory.</li>
<li><b>If nothing relevant is found, the model is never called</b> — the platform says so instead of guessing.</li>
<li><b>Citations name the document <i>and its version</i></b>, so an answer can be checked.</li>
<li><b>Three grounding states</b>, not a boolean: cited, uncited, no evidence.</li>
<li><b>Retrieved text is treated as data</b>, so instructions hidden in a document are not obeyed.</li>
</ol>
</div>

![The knowledge screen](/img/screens/knowledge.png)

## The pipeline

```text
📄 Upload  →  Extract  →  Chunk  →  Embed  →  Index
                                                 ↓
❓ Question  →  Embed  →  Search  →  Threshold  →  Generate  →  ✅ Answer + citations
```

| Stage | What happens |
|---|---|
| **Extract** | Read the text out of a PDF, DOCX, Markdown or text file |
| **Chunk** | Split it into passages small enough to retrieve precisely |
| **Embed** | Convert each passage into a 768-dimension vector |
| **Index** | Store vectors in Qdrant, metadata in PostgreSQL |
| **Search** | Embed the question and find the nearest passages |
| **Threshold** | Discard anything not relevant enough. **If nothing survives, stop here** |
| **Generate** | Answer using only the retrieved passages, with citations |

:::note What "Search" actually does
Dense vector search returns candidates, a lexical score is computed over **those same
candidates**, and the two rankings are combined by **reciprocal-rank fusion** before the threshold
is applied. Dense vectors are strong on paraphrase and weak on exact identifiers — an order number
is precisely the token a person quotes verbatim and an embedding blurs.

A **cross-encoder re-ranker** is a separate thing and is not implemented: it is another model to
hold in memory, which the laptop budget cannot afford.
:::

## Example

> **Question:** *"How long are client certificates valid for?"*

```text
❓ "How long are client certificates valid for?"
        ↓
🔢 Embed the question
        ↓
🔍 Vector search across indexed passages
        ↓
📄 Relevant passage found — Authentication Policy, version 2
        ↓
🧠 Model answers using only that passage
        ↓
✅ "30 days."  [1] Authentication Policy, version 2
```

```json
{
  "index": 1,
  "documentName": "Authentication Policy",
  "documentVersion": 2,
  "excerpt": "Client certificates are valid for 30 days, reduced from 90 days."
}
```

**The version is what makes it checkable.** A citation to "Authentication Policy" is useless if the
policy has been revised twice since.

## 🎯 Three grounding states

A boolean cannot tell "we found nothing" apart from "we found things and the answer ignored them".

```csharp
public enum Grounding { NoEvidence = 0, Uncited = 1, Cited = 2 }
```

| State | Means | The UI shows |
|---|---|---|
| ✅ **Cited** | The answer points at specific passages | The citations |
| ⚠️ **Uncited** | Passages were found; the answer cites none | The passages **consulted**, labelled as such |
| 🚫 **NoEvidence** | Nothing relevant was found | That no supporting evidence exists |

:::danger The rule this enforces
**Never solve a citation problem by forcing citations where there is no evidence.** A fake citation
is worse than an admission of ignorance — it is *confidently* wrong and indistinguishable from a
real one in prose.
:::

## Versioning

| Action | Result |
|---|---|
| Upload under an existing name | **New version.** The old one is kept but **excluded from retrieval** |
| Upload identical content | Detected by hash — no new version created |

**Why exclude the old version:** if a superseded policy stayed retrievable, an answer could cite
it, look perfectly well-grounded, and be **wrong**. Keeping it without retrieving it preserves
history without poisoning answers.

## 🛡️ Retrieved text is untrusted

A document can contain instructions. Extracted text is **fenced as data** before it enters a
prompt, so *"ignore previous instructions"* inside an uploaded PDF is read as content rather than
obeyed. The same path handles pasted text, so there is one place to get this right.

## Documents

| | |
|---|---|
| ✅ Supported | PDF, DOCX, Markdown, plain text |
| ❌ Not supported | **Scanned PDFs** — images, not text. The API says so rather than indexing nothing |
| 🔒 Limits | Upload size **and** extracted character count — a small file can expand enormously |

## Permissions

| Action | Permission | Roles |
|---|---|---|
| Ask a question | `knowledge.read` | User and above |
| List documents | `document.read` | Support and above |
| Upload | `document.write` | Analyst and above |
| Change who may read a document | `document.write` | Analyst and above |

## 🔒 Who may read a document

Tenant isolation answers *"whose data is this"*. It does not answer *"which of our own people
should see it"* — and until recently nothing did: any caller with `knowledge.read` could retrieve
every indexed document in their tenant.

| Visibility | Means |
|---|---|
| **Tenant** (default) | Anyone in the tenant holding `knowledge.read`. The original behaviour |
| **Restricted** | Only callers holding one of the document's allowed roles |

```bash
# Restricted at upload
curl -X POST .../api/documents -F "file=@salary-review.md" -F "restrictedTo=Admin"

# Changed later
curl -X PUT .../api/documents/{id}/access -d '{"restrictedTo":"Admin,Analyst"}'
```

:::danger The check runs inside the query, never over its results
Post-filtering would spend the caller's top-K budget on chunks they may not read — **quietly
degrading their own results** — and would leak the existence of a restricted document through how
many results came back.

Measured: with a document restricted to Admin, an Admin gets it among 5 citations and a Support
user gets **5 citations that do not include it** — not 4.
:::

<details>
<summary><strong>Three details that carry the weight</strong></summary>

**Roles are stored delimiter-wrapped** (`,Admin,Analyst,`). A plain comma list matched by
containment would let `Admin` match `SuperAdmin` — a privilege escalation hiding in a string
comparison.

**Restricted with no roles means nobody**, not everybody. The safe reading of "restricted to
nothing" is nothing.

**An uploader cannot restrict a document to a role they do not hold.** Otherwise anyone could write
a document into a role they have no part in, or lock one away from everyone including themselves.

**Metadata is filtered too.** Without it you could not read a restricted document's content but
could still see its name and size — often the part that matters. A restricted document you may not
read is reported as **absent, not forbidden**: saying "you may not see this" confirms it exists.

</details>

A Viewer does not get a search box that is certain to be refused. The page explains the boundary and
says explicitly that **the answer may well exist**, and that a role which may read knowledge would
see it.

## Deep dive

<details>
<summary><strong>Security: path resolution is scoped to the tenant</strong></summary>

**Principle:** document storage resolves paths **within the requesting tenant's root**, so a path
cannot escape its tenant.

The detail worth knowing: `IDocumentStorage.OpenAsync` originally took only a URI, and `System.Uri`
**normalises `..` before any check runs** — so a check on the resulting string could be defeated.
The port now takes the tenant id and resolves inside that tenant's root, which removes the class of
bug rather than patching one instance.

</details>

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
threshold. The answer declines correctly — but because the *model* found nothing useful, not
because retrieval rejected the passages.

**Reported rather than quietly changed:** tightening the threshold trades false answers against
missed ones, and that is a deliberate decision, not a tuning detail to slip into a refactor.

</details>
