# Deep research

Answers an open question by reading several public web pages and reporting what they say, with a
citation for every claim.

This is the only workflow that lets content the platform did not write influence what the platform
does next — a page it reads can suggest further reading. Most of the design below follows from
that.

## Shape of a run

```
plan → search → filter candidates → fetch (parallel) → read each source (serial) → synthesise
```

Deterministic, not an agent loop. An agent with a search tool deciding when it has read enough is
more adaptive and is unbounded in exactly the dimension that costs money: every extra source is a
fetch plus a model call, and the thing deciding how many to read is reading pages that recommend
more pages. Fixing the shape means the cost of a run is known before it starts, from configuration
rather than from a model's judgement.

Each source is read in **its own model call**. That is the main injection control: a page carrying
instructions is confined to one call whose output is a structured assessment, so the synthesis step
— the one that writes the answer — never sees raw page text. By then every claim is a sentence
attributed to a numbered source, which makes a hostile page an ordinary sourcing problem a reader
can check rather than an instruction in the prompt that produced the answer.

## The SSRF boundary

`OutboundUrlPolicy` is the one place a model-supplied URL becomes a socket. The threat is not that
the model browses something embarrassing; it is that "fetch this URL" asks the server to make an
authenticated-by-network-position request on the attacker's behalf. `http://169.254.169.254/`
returns cloud credentials on AWS, Azure and GCP alike, and `http://localhost:5432/` probes the
database — neither needs the body to come back to be useful, since timing alone maps the network.

Three layers, each defeating an evasion the others do not:

1. **Shape.** Only `http`/`https` — `file:`, `ftp:`, `data:` and especially `gopher:` (which can be
   shaped into arbitrary bytes on an arbitrary port) are refused. No credentials in the URL, since
   `https://allowed.example.com@10.0.0.1/` has host `10.0.0.1` and reads in a log as the other
   thing. Ports limited to 80/443/8080/8443, because an allow-listed host on an arbitrary port is a
   port scanner.
2. **Allow-list.** `Security:AllowedOutboundHosts`. **Empty means no outbound fetching at all**,
   which is the default. A bare entry does not cover subdomains — allow-listing one page of a site
   that hosts user content must not silently allow `attacker.example.com`. Write `*.example.com`
   when subdomains are what you mean.
3. **Address.** Private, loopback, link-local, CGNAT, multicast and reserved ranges are refused,
   IPv4 and IPv6, including `::ffff:127.0.0.1` — loopback wearing an IPv6 coat.

Layer 3 matters even with layer 2 in place: anyone who can create a DNS record on an allow-listed
domain points a permitted name at `127.0.0.1`.

### Where the check happens

Validation runs three times, and the repetition is the point:

- On the URL, before the request.
- **On every redirect hop.** `AllowAutoRedirect` is off. A 302 is a second URL chosen by the remote
  server, so it earns a full check; left to `HttpClient`, an allow-listed page redirecting to the
  metadata endpoint would be followed with nothing looking.
- **At connect time**, in `SocketsHttpHandler.ConnectCallback`, on the address actually being
  dialled. Validating a hostname and then letting the stack resolve it independently leaves a DNS
  rebinding window in which the answer that passed and the answer that gets dialled differ.
  Connecting to the already-checked address closes it, because there is no later resolution.

`SafeHttpFetcherTests` proves this against a real socket: `localhost` is on the test allow-list, so
it passes the hostname check, and must still be refused when the socket opens.

### What a refusal says

`fetch.address_not_allowed`, and nothing more. Connection errors name internal hostnames and
addresses, which is precisely what an SSRF probe is trying to collect. The detail is logged; the
caller gets the code.

## Bounds

| Setting | Default | Bounds |
|---|---|---|
| `MaxSubQueries` | 4 | Searches per run |
| `MaxResultsPerQuery` | 5 | Candidates per search |
| `MaxSourcesFetched` | 8 | Total pages fetched |
| `MaxParallelFetches` | 3 | Concurrent outbound requests |
| `MaxPageBytes` | 2 MB | Response body, counted while reading |
| `MaxPageCharacters` | 20,000 | Text kept per page |
| `FetchTimeoutSeconds` | 20 | Per page |
| `MaxRedirects` | 3 | Hops, each re-validated |

`Content-Length` is never consulted — it is a claim by the remote server, and a server that wants to
exhaust this process understates it.

Fetches run in bounded parallel; the per-source model calls do not. A local model runtime serialises
generation anyway, so concurrent calls would queue rather than overlap, and on a small machine they
would compete for the memory that is already the tightest resource.

## Extraction

`HtmlTextExtractor` reduces a page to readable text. It is not a parser and does not try to be: what
goes downstream is text for a model to read, so the requirement is that visible prose survives and
that nothing which was never visible gets promoted into it.

Script bodies, style blocks and HTML comments are **removed, not stripped of tags**. A script block
is full of text that reads like instructions, and a comment is where a page hides text meant for an
automated reader rather than a human one. Navigation, headers and footers go too — on most pages
they are the majority of the words and would push the article out of the extraction budget.

Every pattern that can scan across the document carries a 2-second match timeout. The lazy `.*?`
forms are quadratic on a page with many unclosed `<script>` tags, and the page size is chosen by the
same party that chose the tags. On timeout the extractor falls back to dropping all tags and marks
the result truncated, so a crafted page is a degraded read rather than a stalled worker.

An HTML library was considered and rejected: AngleSharp builds a full DOM — a large dependency and a
parser attack surface — to produce a string a handful of regexes already produce. If extraction
quality becomes what limits research results, that is a demonstrated requirement and the point to
revisit it.

## Providers

`Research:Provider` selects the adapter, once, at registration. Nothing in business logic asks which
provider is in use.

- **`none`** (default) — `DisabledWebSearch`, a null object so the workflow has one code path. Its
  refusal names the settings to change.
- **`searxng`** — a self-hosted metasearch engine, the local-and-free path. Every commercial search
  API needs a key and a billing relationship, which would make deep research the one feature that
  could not be demonstrated on a laptop.
- **`brave`** — the paid path, present so the port has more than one implementation. An abstraction
  with a single adapter is a guess about the future rather than a seam.

An unrecognised name falls back to `none` rather than throwing, so a typo does not take the
application down, and the refusal a caller gets names the setting to fix.

### Running SearxNG locally

```bash
docker compose --profile research up -d
```

Behind a profile because it is needed for one workflow, and on a small machine every idle container
competes for the memory the model needs. Then set `Research:Provider` to `searxng` and list some
hosts in `Security:AllowedOutboundHosts` — until you do, every fetch is refused.

`docker/searxng/settings.yml` enables the `json` format. SearxNG serves HTML only by default and
answers a JSON request with a 403 that looks exactly like a network problem; this is the most common
reason a local research run fails to start.

## Capabilities

`web_search` and `fetch_page` are capabilities, not services the workflow calls directly, so they go
through `CapabilityInvoker` like everything else: permission checked, call timed out, result
bounded, invocation audited. Web access is exactly the kind of thing that should be visible in an
audit trail afterwards — and it is, per URL, with the reason for every refusal.

Both require `research.execute`, which is separate from the read permissions on purpose: "may query
our systems" and "may cause our servers to talk to the internet" are different decisions. Analyst
and Admin hold it; Support, User and Viewer do not.

Neither is exposed over MCP. An external MCP client reaching `web_search` would be using this
deployment's network position and search quota to run its own searches.

## Defects found while building this

**Candidates were attempted in search-rank order.** With a narrow allow-list the entire fetch budget
went on refusals while a permitted source sat at rank four: a run found eight candidates, spent all
three attempts on hosts that were never going to be allowed, and reported that nothing could be
fetched — with Wikipedia in the results it never reached. Candidates are now filtered through the
same `OutboundUrlPolicy` before the budget is counted. That filter permits nothing; every fetch
still goes through the capability, which checks again. It only stops the workflow spending its
budget on calls whose answer is already known.

**A blocked connection was reported as a network failure.** The connect callback runs inside the
HTTP stack, which wraps whatever it throws in `HttpRequestException`. Catching only the bare type
meant the refusal was real — nothing was ever connected to — but it surfaced as "the page could not
be retrieved", indistinguishable from the site being down. A security refusal that reads as a
network blip is one nobody investigates.

**A schema the provider would not compile, failing silently.** Ollama refuses `"maxLength": 2000`
— measured, reproducible across a restart, and specific to that value, with 1999 and 2001 both
compiling. When it refuses, structured output falls back to prompt-based JSON and the workflow
carries on with constrained decoding switched off and nothing saying so. The unconstrained model
then wrote `keyFindings` in a shape that would not deserialize, and every source read failed naming
a field that had nothing wrong with it. Two contracts written in earlier phases had been running on
that fallback path since the day they were written.

`SchemaCompilationEvals` now asks the provider directly whether each contract compiles. A unit test
asserting a rule was tried first and encoded a guess about `minLength` that turned out to be wrong;
asking the runtime that holds the opinion is the only version that stays true.

**Fields the model never answered.** `SourceAssessment.Relevant` was not marked `[Required]`, so it
was absent from the generated schema, so a small model did not emit it — and absent deserialised to
`false`. A run fetched the Wikipedia article on connection pools, produced an excellent summary of
it, and discarded it as irrelevant. Nothing had misjudged anything; the field was never answered.
The same latent bug sat in `SearchQueries` (an empty plan silently fell back to searching the raw
question) and in `Confidence` (an omission would have reported zero confidence as though measured).

All are required now, and a source is additionally treated as usable when it produced findings
regardless of the boolean: a single unanswered flag should not be able to discard every source that
was fetched and read.

## Known limits

- **Answer quality tracks the model.** On `qwen2.5:1.5b` the synthesis often omits the `[1]` markers
  it is asked for. Citation validation catches it and the source list is then headed "Sources read
  (the answer did not reference them individually)" rather than "Sources", so the rendering never
  implies attribution the text does not have.
- **Soft 404s are read as pages.** A site answering `200 OK` with a "Page not found" body is fetched
  and read like any other. In practice the reading step correctly reports it as not relevant, which
  is the right outcome by a slightly wrong route.
- **Snippets are not evidence.** Search result titles and snippets are written by the pages they
  describe. They are bounded and used for ranking and labelling only; nothing is claimed from a
  snippet without fetching the page.
- **No robots.txt handling.** The fetcher identifies itself honestly and is bounded, but it does not
  read robots.txt. A deployment fetching at scale should add it.
- **The step budget can cut reading short.** A run that reaches `MaxSteps` answers from the sources
  it has rather than failing, and says how many were excluded.
