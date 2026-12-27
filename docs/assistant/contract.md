# RAG Educational Assistant contracts

The API serves the Assistant through the `AskAssistantQuery` handler. It is disabled by default.

## Learner API

`POST /api/assistant/ask` uses the authenticated BandUp access cookie, `Content-Type: application/json` (optionally with `charset=utf-8`) and `X-Requested-With: bandup`. For browser requests use `credentials: "include"` from the configured frontend origin. Send an English question in the only request field.

```json
{"question":"How do I distinguish False from Not Given?"}
```

The API derives identity from the cookie session. Unknown keys, duplicate keys and malformed JSON are rejected. The UTF-8 body is limited to 8,192 bytes including JSON escapes and whitespace. The question is limited to 1,024 UTF-16 code units and the submitted retrieval query must fit the configured Card 4 limits. The route sets `Cache-Control: no-store` on success and application-handled errors. It uses a server-generated `X-Request-Id` for support.

An answered response returns HTTP 200 with an English answer and one or more citations. This example uses a synthetic lesson ID and excerpt.

```json
{
  "status": "answered",
  "answer": "False means the passage contradicts the statement.",
  "citations": [
    {
      "sourceKind": "lesson",
      "sourceId": "f6a05ec9-b611-4b79-9e97-dfc171512f14",
      "sourceRevision": null,
      "field": "body",
      "exampleId": null,
      "start": 0,
      "length": 50,
      "excerpt": "False means the passage contradicts the statement."
    }
  ]
}
```

Citations refer to the current approved content used by the answer. `sourceKind` is `lesson` or `readingPassage`. The latter carries its exact published revision ID and version. `field` is `title`, `body` or `example`. For `example`, match the citation's `exampleId` to an example's `id` in the learner lesson response. Offsets address the example's canonical evidence sentence, newline and paraphrase. `start` is zero-based and `length` is positive. Both count UTF-16 code units within the original field. Resolve the source with the existing authenticated `GET /api/lessons/{lessonId}` or `GET /api/reading/passages/{passageId}` route. Render the answer as text.

Insufficient approved evidence or an out-of-scope question returns HTTP 200 with a server-authored abstention.

```json
{"status":"noAnswer","answer":"I don't have an answer.","citations":[]}
```

| HTTP status | Future endpoint behavior |
|---|---|
| 400 | `VALIDATION_ERROR` for invalid input or missing cookie CSRF header. `UNSUPPORTED_LANGUAGE` for a clearly unsupported language. |
| 401 | `UNAUTHORIZED` for an absent, invalid or inactive session. |
| 413 | `VALIDATION_ERROR` when the request exceeds 8,192 bytes, including streamed bodies. |
| 415 | `VALIDATION_ERROR` for an unsupported media type or charset. |
| 429 | `ASSISTANT_RATE_LIMITED`, with `Retry-After` when available. |
| 503 | `ASSISTANT_UNAVAILABLE` when disabled, `ASSISTANT_BUSY` when process capacity is occupied, `ASSISTANT_RETRIEVAL_UNAVAILABLE` for unavailable or busy Search, `ASSISTANT_PROVIDER_UNAVAILABLE` for provider failure, `ASSISTANT_TIMEOUT` for deadline expiry, `ASSISTANT_INVALID_RESPONSE` for invalid model output, or `ASSISTANT_EVIDENCE_CHANGED` for stale evidence. |
| 500 | `INTERNAL_ERROR` for unexpected application errors. |

Use BandUp Problem Details for handled errors. Provider messages, secrets and drafts stay server-side.

## Learner personalization

The Assistant uses the signed-in learner's submitted Reading attempts for the question types named in the question. It reads weighted accuracy from the current UTC calendar day and the preceding 29 UTC dates, capped at the server's current time. Unanswered questions remain in the denominator. Types with fewer than three question slots are omitted. For each eligible type the provider receives the question-type label, accuracy rounded to one decimal place, and up to two classified patterns with counts from the latest submitted attempt. A perfect latest attempt yields no error patterns. Questions without a recognized type and learners with insufficient data get neutral guidance. There is no attempt finalization in this read path.

Metrics influence which relevant excerpts the model emphasizes. After a valid answered selection and final evidence revalidation, the server can complete and order an approved lesson's three True/False/Not Given rules or three sentence-completion checks for a focused instructional question. Expansion requires that every selected excerpt already belongs to that checklist in one lesson chunk. A relevant latest error moves its corresponding rule first. A perfect latest attempt leaves the checks in the neutral order. For a selected worked solution contrasting False with Not Given, a relevant error can move the corresponding setup sentence first when both setups are available. The complete solution stays in the answer. Without the matching lesson evidence and learner context, the server uses the validated selection as returned by the model.

The server sends no stored learner ID, attempt identifiers, answer keys, raw answers, essays or private history records. The question itself is forwarded verbatim, including anything the learner types into it. The excerpt and citation requirements apply to every answer, including personalized answers.

## Evidence preparation

`AssistantEvidenceRetrieval.PrepareAsync` validates the original question before retrieval. It accepts up to 1,024 UTF-16 code units, rejects invalid UTF-16 or control characters other than tab and line breaks, and screens for clearly unsupported scripts. A question written entirely in non-Latin letters, or with only labels such as IELTS or TFNG in Latin letters, is unsupported. Questions with Latin-script wording interspersed with names in other scripts can proceed. This is a conservative input screen. It cannot reliably identify other languages written in Latin script.

The rewrite removes a short list of opening phrases and expands unquoted `TFNG` and `T/F/NG` to `True/False/Not Given`. The original question stays intact for later generation. Search applies its configured character and token limits on each retrieval call. A distinct rewrite rejected by Search, a selection with no selectable spans, or no literal topic-term overlap allows one retrieval using the original question. Capacity, disabled Search, unavailable generations and authorization failures follow the error path. Cancellation propagates. The second retrieval replaces the first selection so evidence stays tied to one snapshot.

The service uses the five Card 4 hits and permits up to 8,192 UTF-16 code units of evidence. A wholly contained span of the same source, revision and canonical field can be omitted. Partially overlapping chunks with unique text are kept within the budget. The service keeps exact chunk text, assigns `e1` through `e5` and returns a Search selection for revalidation. A completed search with no candidate chunks yields an empty selection. A selection with no selectable spans skips generation. Selectable spans still require answerability assessment. Literal term overlap is used only to decide whether to try the original query. The existing reranking default remains disabled.

The handler uses `ISearchEvidenceValidator.RevalidateAsync` immediately before provider dispatch and after a successful provider call. Each short PostgreSQL snapshot checks account activity, the original caller, the active processing generation, the exact index rows, live publication, revision and fingerprint, and each original citation span. Any changed chunk invalidates the entire selection, including chunks the model did not cite. Revalidation performs no inference. The provider call runs outside database transactions. A concurrent change can still commit after the final snapshot.

## Structured model output

The strict provider schema is `assistant_answer_v3`. The server sends fixed system instructions and a separate JSON user message containing the original question and selected evidence units as `{id, text, kind}`. Units use sentence or line boundaries where possible, with bounded splits for longer text. A bounded paraphrase pair can form one unit. IDs are opaque and local to the current request. The question and evidence are untrusted. The client sends no tool definitions and executes no tool calls or browsing. Durable source IDs, stored learner records, and non-public assessment answer keys stay outside the provider projection.

```json
{"status":"answered","segments":["s3"]}
```

```json
{"status":"noAnswer","segments":[]}
```

The resolver accepts one to four distinct span IDs in answer order and zero for abstention. Each ID selects one complete server-defined unit. The server rejects unknown, invalid, and duplicate IDs, enforces the 400-code-unit span and 16,384-code-unit draft limits, and rejects unknown fields, duplicate properties, and malformed output. It renders each exact original substring with a matching UTF-16 citation and deduplicates identical source spans. The provider supplies no answer text, ranges, offsets, source URLs, or durable source IDs.

The Assistant classifies marked lesson exercises using the canonical, fingerprint-validated lesson body from the existing Search snapshot. Reading passages, instructional lesson text and published paraphrase examples remain selectable. A complete self-check with its option labels and corresponding authored solutions has a single ID. No raw option or isolated answer key receives its own ID. Selecting a setup sentence automatically appends the same complete worked solution, within the four-span output limit. This gives personalization a grounded opening while preserving the judgments and explanations. The Assistant omits incomplete or over-limit marked exercise blocks and cannot recover unlabelled exercise semantics. The full lesson body remains server-side and only selected chunk spans reach the model.

The Assistant abstains before generation when a question refers only to generic entities or outcomes and supplies no identifying topic. The prompt also requires a uniquely identifiable referent and direct evidence for each essential requested fact, including matching the entity, study, quantity, time, negation, and qualifiers. It permits an exact correction when evidence directly disproves a premise and makes the requested fact inapplicable. For short, explicit people-count questions, an extractive answer must include an explicit count of people in the selected text. A failed count check yields the standard `noAnswer`. These checks recognize a limited set of formulations. Other questions still rely on the model's evidence selection. Empty retrieval skips the provider. A provider failure, invalid selection, or changed evidence produces an error.

These checks guarantee exact wording and source provenance as of the final authorization and publication snapshot. An exact excerpt can still be irrelevant, omit a qualification, or mislead when ordered alongside another excerpt. Approved evidence remains untrusted and may contain instruction-like text. Render answers as text. Semantic support, correct abstention and the quality cost of verbatim-only answers still require real-provider and human review under FS §9.4.

## Configuration

The Assistant uses its own keyed client over the same AvalAI transport. Supply the settings to the API process when activation is approved. Use environment variables with double underscores or the existing secret store. For Compose deployments, pass them to the API service through deployment configuration. Setting an interpolation variable in an environment file alone does not inject it into the container.

| Key | Default |
|---|---|
| `AI:Assistant:Enabled` | `false` |
| `AI:Assistant:RequestTimeout` | `00:00:15` |
| `AI:Assistant:RequestsPerMinute` | `6` per account, valid range 1–120 |
| `AI:Assistant:MaxConcurrentRequests` | `2` per API process, valid range 1–8 |
| `AI:Assistant:AvalAI:BaseUrl` | `https://api.avalai.ir/v1` |
| `AI:Assistant:AvalAI:Model` | `gpt-4.1-mini` (provisional) |
| `AI:Assistant:AvalAI:MaxOutputTokens` | `800` |
| `AI:Assistant:AvalAI:ApiKey` | Unset. Supply `AI__Assistant__AvalAI__ApiKey` through secret configuration. |

When enabled, Assistant requires an HTTPS `/v1` base URL, a model name, a bearer token, an output limit between 1 and 4,096 tokens, and a positive timeout of at most one minute. One deadline runs from body reading through retrieval and fallback, the learner reads, both evidence checks, generation and response validation. The adapter receives the remaining time and enforces the configured completion-token cap. Retrieval uses Card 4's query-token limits and the Assistant bounds the question and selected excerpts before serialization. Each admitted question can dispatch one provider call. Caller cancellation propagates. The quota uses a fixed one-minute window per authenticated account in each API process. Global admission has no waiting queue. It takes a permit after the header and declared-size checks and holds it through body reading and processing. Writing uses `AI:AvalAI`, `Writing:Processing:RequestTimeout` and its own schema, response normalization and durable retry policy.

The Assistant route uses the private telemetry boundary from authentication through response completion. Logs retain route, latency, controlled outcomes and provider-reported total tokens when available. Assistant request logs omit account identifiers and request payloads. The API suppresses private Sentry events, transactions, breadcrumbs, logs and metrics, including captures associated with the route after the private scope ends.

The isolated evaluation host can observe bounded provider and draft rejection reasons and compare selected Search chunks against expected corpus excerpts. The API registers no observer. Diagnostic reasons are internal and do not change public errors or add production log fields. See the [diagnostic protocol](../../tools/assistant/README.md#diagnostic-replays-and-development-evaluation).

See the [pre-benchmark review](evaluation-preflight.md), [reviewer packet](evaluation-review.v2.md), and [rehearsal and live run instructions](../../tools/assistant/README.md).
