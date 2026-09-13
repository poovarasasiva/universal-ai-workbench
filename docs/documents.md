# Document upload

A file arrives from outside the system, gets read by a parser, and its text ends up in a prompt.
That is three trust transitions in one request, and the order of operations in
`DocumentEndpoints.UploadAsync` is where they are handled.

## The upload path

```
permission -> size -> extension -> signature -> buffer -> parse -> ingest -> store -> record URI
```

Each step is a gate for the one after it. A file that fails validation never reaches a parser, and
a file that fails parsing never reaches the vector store or the disk.

**Permission.** `document.write` on the caller. Checked before the body is touched, so an
unauthorized upload costs nothing.

**Size.** 25 MB (`DocumentLimits.MaxUploadBytes`). Bounds what reaches the disk.

**Extension.** `DocumentParserRegistry.Resolve` picks the parser. An unsupported format is refused
with the list of supported ones, because an error the caller cannot act on is a support ticket
rather than a rejection. The registry refuses at construction if two parsers claim one extension —
otherwise which parser runs would depend on registration order.

**Signature.** The declared content type and the extension are both supplied by the caller, so
neither is evidence. `FileSignature.Verify` reads the leading bytes: `%PDF` for PDF, the zip local
file header for DOCX. Text formats have no signature and are bounded by the parser instead.

The point is not that a disguised file would necessarily do harm — the parsers are bounded either
way — but that a `.txt` which is really a zip would be handed to the text parser and produce
garbage, and a zip handed to the DOCX parser is where the expansion risk lives.

**Buffer.** The stream is buffered in memory after the signature check, not re-opened, so the
parser and the store see exactly the bytes that were validated rather than a second read that could
differ.

**Parse.** See below.

**Ingest, then store.** This ordering is deliberate and was wrong at first — see *The v1 defect*.

## Limits

Two separate ceilings, because they defend different things.

| Limit | Value | Defends |
|---|---|---|
| `MaxUploadBytes` | 25 MB | What reaches the disk |
| `MaxExtractedCharacters` | 2,000,000 | What reaches the embedding model and vector store |
| `MaxPdfPages` | 2,000 | Extraction cost, which scales with pages not bytes |
| `MaxCsvRows` | 50,000 | Row count independent of field size |
| `MaxCsvFieldCharacters` | 4,000 | One pathological cell dominating a chunk |

The extraction limit has to be separate from the upload limit because compressed formats expand: a
few hundred kilobytes of DOCX is a zip, and a zip can be crafted to unpack into gigabytes.

When a limit is hit, the response carries `truncated: true` and a warning. This is surfaced rather
than buried — a caller told the file was indexed will trust an answer drawn from part of it.

## Parsers

Every parser treats its stream as hostile. The interesting failures are not malformed files, which
simply throw, but files that are structurally valid and adversarially large. Each stops at a bound
rather than reading to the end.

**Plain text / Markdown** — read in 8 KB blocks up to the extraction ceiling. A BOM is stripped
rather than indexed.

**CSV** — rendered as `column: value` lines, not kept as comma-separated text. Retrieval works on
meaning, and a bare row carries none once separated from its header: `status: Delivered` is
retrievable, `ORD-1001,Delivered,4850.00` is not. Rows are separated by a blank line so the chunker
can split on a record boundary.

A CSV library was considered and rejected. Quoted fields and doubled quotes are the only parts that
matter here, they are about twenty lines, and the alternative is a dependency carried for the life
of the project. Newlines inside quoted fields are the known gap: the parser reads line by line to
stay bounded, so such a field is split across rows rather than corrupting the parse.

**JSON** — flattened to `path: value` for the same reason (`customer.address.city: Berlin`). Depth
is capped at 20, which is the denial-of-service shape for a recursive walk. Values use
`GetRawText` rather than `ToString`, which reformats — a boolean came back as .NET's `True` and
`1.50` came back as `1.5`, both forms the source document never used and a model would quote back.
Nulls are omitted rather than indexed as the word "null", which would read as a statement.

**PDF** — `ContentOrderTextExtractor`, which reads in the order the content stream declares. That
follows reading order far more often than raw glyph positions, which interleave columns and produce
text that embeds badly and quotes worse. Page markers give the chunker a boundary and a citation
somewhere to point.

Scanned PDFs are the known gap: a page of images yields no text, and the parser reports that rather
than silently indexing an empty document. Optical recognition belongs to the cloud profile; there
is no free local equivalent worth the dependency.

**DOCX** — the one format with a genuine decompression-bomb risk. The extraction ceiling is checked
*inside* the element loop rather than after the document is read, so a bomb stops early instead of
exhausting memory first and being measured afterwards. Tables are rendered as `cell | cell` lines,
since a table flattened into a run of words loses the row structure that made it meaningful.

Parser exceptions are logged, never returned: a library exception carries structural detail about
the file and about the parser version in use.

## Storage naming

`SafeFileName.Create(documentId, version, originalName)` produces
`{documentId:N}-v{version}-{stem}.{ext}`.

Directory traversal is the obvious risk. The less obvious ones are Windows reserved device names,
trailing dots and spaces that Windows silently strips, and control characters. Rather than
blocklisting those individually — the list is longer than anyone remembers — the stem keeps only
letters, digits, `-` and `_`, and the id prefix means two uploads of `report.pdf` never collide.

`LocalFileStorage.ResolveWithinRoot` resolves the full path and then verifies it starts with the
root plus a separator, so a name that somehow survived still cannot escape.

Verified: uploading `../../../../etc/passwd.txt` landed at `acme/<id>-v1-passwd.txt`.

## The v1 defect

The storage name is built from the document id and version. Neither exists until a version has been
created — so storing before ingesting meant guessing, and the guess was always `v1`. A second
upload of the same document was indexed as version 2 and filed on disk as v1, overwriting v1's
bytes.

The fix was to reorder: ingest first, then store with the real id and version, then record the
location with `IDocumentStore.SetStorageUriAsync`. Ingesting first also means a file is never
stored for content that could not be indexed, so a failed ingest leaves nothing orphaned.

Verified after the fix:

```
01a099b8ceee743493b5663f32b6085d-v1-naming-check.txt
01a099b8ceee743493b5663f32b6085d-v2-naming-check.txt
```

## Versioning

Re-uploading identical bytes produces `alreadyIndexed: true` and no new version — re-embedding
would burn compute for the same vectors and churn the history for no semantic change.

Changed content creates a new version. The new version is indexed *before* the old one is removed
from the vector store: doing it the other way leaves a window where the knowledge base has no
answer at all, which is worse than briefly having two.

Superseded versions are listed rather than hidden by `GET /api/documents/{id}/versions`. A reader
checking a citation needs to see that version 2 replaced version 1, and when.

Verified: a revised document was indexed as v2 and retrieval cited v2's wording, not v1's.

## After parsing

Extracted text is untrusted input from that point on, and is deliberately not treated as special.
It goes through the same ingestion path as pasted content, which fences retrieved passages as data
before they enter a prompt. A document that contains instructions is a document that contains
instructions; it is not a second injection surface needing its own defence.

## Endpoints

| Method | Route | Permission |
|---|---|---|
| `POST` | `/api/documents` | `document.write` |
| `GET` | `/api/documents` | `document.read` |
| `GET` | `/api/documents/{id}/versions` | `document.read` |
| `GET` | `/api/documents/formats` | — |

All are tenant-scoped by the EF global query filter. Verified: acme found its document; contoso ran
the identical query and got zero results.

## What is not covered

- **No malware scanning.** Files are stored and parsed, not scanned. A cloud profile would put
  Defender for Storage or an equivalent in front of the store.
- **No OCR**, as above.
- **No `.doc`, `.xlsx`, or `.pptx`.** Each needs its own parser and none has a demonstrated
  requirement yet.
- **Storage is local disk.** `IDocumentStorage` is the port; Blob Storage is the Phase 15
  adapter.
