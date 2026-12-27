# Assistant pre-benchmark integration review

The results below describe the original v1 rehearsal. The independent review corrections are frozen in the [v2 reviewer packet](evaluation-review.v2.md), with the current preflight and benchmark commands in the [evaluation protocol](../../tools/assistant/README.md).

## Acceptance source

BandUp Feasibility Study v3.0, §9.4, page 21 of 29, calls for 20 RAG questions and human review of both answer and source correctness. The thresholds are at least 8 of 10 questions with approved answers receiving both a correct answer and a correct source reference, at least 9 of 10 questions without an answer receiving an explicit abstention, and zero references to nonexistent sources. Card 4's retrieval thresholds and Writing's latency target are separate.

The [frozen dataset](../../tools/assistant/evaluation.v1.json) has 10 answerable cases, 10 unanswerable cases, 10 challenge cases and 4 cases in two paired personalization scenarios. The judgments are proposed. Card 4's approval was for the published content and Reading keys. Independent review of the Assistant question judgments and live results remains a separate step.

## Phases 1–4 review

| Area | Finding |
|---|---|
| Grounding | The [Assistant handler](../../src/BandUp.Application/Features/Assistant/AskAssistantHandler.cs) sends fixed instructions with a separate untrusted user message. The [response resolver](../../src/BandUp.Application/Features/Assistant/AssistantModelResponse.cs) requires contiguous approved excerpts and an evidence ID for each segment. This rejects fabricated wording. Relevance, omitted qualifiers, and the ordering of separately valid excerpts remain quality risks for the live review. |
| Citation validation | The [Search recheck](../../src/BandUp.Application/Features/Search/SearchEvidenceValidator.cs) verifies the original caller, active generation and exact selection. Checks before and after generation reject changed evidence. Publication can change after the final snapshot. The preflight compares all 86 chunk texts and locators with Card 4 and independently resolves returned spans. |
| Personalization | The [learner context](../../src/BandUp.Application/Features/Assistant/AssistantLearnerContext.cs) reads only the authenticated learner's relevant aggregates and the latest error-pattern counts. It excludes sparse question types and clears latest mistake patterns after a perfect attempt. There is no attempt finalization in this read path. The offline provider checks all four synthetic profiles at the wire boundary. Whether the model changes teaching emphasis remains a human judgment. |
| Authorization and privacy | The [endpoint](../../src/BandUp.Api/Endpoints/Assistant/AssistantEndpoints.cs) uses cookie authorization, the existing CSRF check, a bounded body, no-store responses, and process-local limits. The [private logging boundary](../../src/BandUp.Infrastructure/Logging/WritingTelemetryBoundary.cs) also recognizes the Assistant path after the request scope unwinds. The fixture uses disposable synthetic accounts. The projected benchmark output retains only verified excerpts and safe metadata. |
| Provider compatibility | The [shared adapter](../../src/BandUp.Infrastructure/AI/AvalAiLanguageModelClient.cs) sends one HTTPS Chat Completions request, with strict schema, a completion-token cap, no tools, a deadline and separate Assistant settings. The rehearsal checks the outbound contract to an intercepted provider and the response envelope. Actual account access, strict schema support and real response behavior for AvalAI's gpt-4.1-mini remain unverified. |

No production change is required for the offline rehearsal. The review did not establish the real provider's quality or availability. The live evaluation needs independent question review, authorization for paid calls with an Assistant evaluation credential, and review of the actual outputs. The shared VPS still needs capacity verification. See [execution and scoring](../../tools/assistant/README.md).

## Verification

The Release solution build succeeded with zero warnings and errors. The focused integration run passed 92 tests. The one live evaluation test was deliberately skipped. The scorer was checked at both FS thresholds, including the zero-fabrication gate, independence of challenge cases, and rejection of offline results for human acceptance scoring.

The final offline run exercised all 34 authenticated requests using the pinned MiniLM bundle and PostgreSQL. It returned 17 canned answers and 17 canned abstentions, with zero failed requests, unresolved citations or invalid spans. All four synthetic learner payloads matched their plans. The local TestServer p50 was 152.0 ms and p95 was 238.8 ms. The offline provider supplied 1,428 synthetic tokens in 34 usage records. The answer, citation correctness and personalization judgments remain pending. The FS pass field is empty until a complete live run receives independent review.
