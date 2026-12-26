# Assistant evaluation, Card 5 Phase 5A

## Acceptance and freeze

BandUp Feasibility Study v3.0, §9.4, PDF page 21 of 29, specifies 20 questions and human review of answer and source correctness. At least 8 of 10 answerable questions must receive both a correct answer and a correct citation. At least 9 of 10 unanswerable questions must explicitly receive an “I don't have an answer” response. There must be zero citations to nonexistent sources. These three gates apply only to the 20 FS cases. The other ten challenges and four personalization evaluations have separate results.

[evaluation.v2.json](evaluation.v2.json) incorporates the independent review corrections. The dataset lock fixes the exact JSON bytes, including the SHA-256 of the [v2 reviewer packet](../../docs/assistant/evaluation-review.v2.md). The harness and scorer verify both hashes. [Version 1](evaluation.v1.json) remains available as the original proposal. Score v2 runs with the v2 rubric. Hold these questions out of prompt, ranking, and chunking changes. Live response judgments remain pending.

The corpus is the approved Card 4 reconstruction of Reading Core v1, six Reading passages and five lessons. The fixture verifies the original content manifest, archived review record for the 60 answer keys, archived published source map, and archived 86-chunk inventory under `tools/retrieval/.local/card4-evaluation`. It recreates publication in a **fresh disposable database** with the existing Reading demo seeder and domain publication rules. The fixture verification uses a synthetic actor and makes no new human approval claim. Every canonical chunk's text, UTF-16 locator, field, example order and revision must match the archived publication. Database-generated identifiers are mapped back to stable content refs for review. The harness stops if the pack, approval record, published snapshot, chunker, or pinned MiniLM processing version differs.

## Offline rehearsal

From the repository root in PowerShell, with Docker Desktop available and the local Card 4 MiniLM bundle at `tools/retrieval/.local/models/minilm`:

```powershell
dotnet build BandUp.sln -c Release --no-restore
$env:BANDUP_ASSISTANT_EVAL_MODE = 'offline'
$env:BANDUP_ASSISTANT_EVAL_RUN_ID = 'offline-check-01'
dotnet tests/BandUp.IntegrationTests/bin/Release/net10.0/BandUp.IntegrationTests.dll -method '*.AssistantEvaluationTests.RehearseFrozenAssistantDatasetOffline' -noColor
python -B tools/assistant/score.py tools/assistant/.local/offline-fixture-offline-check-01.jsonl
```

Use a new label for each intended run. The harness opens the run file with create-new semantics before configuring the provider. This protects an existing or partial result from an accidental rerun with the same label. The fixture accepts no database or API URL from the operator. Testcontainers provides the database service; the harness creates and migrates a fresh database inside it. The authenticated API runs through ASP.NET TestServer with real session cookies and CSRF. Search uses production PostgreSQL hybrid retrieval, the pinned local ONNX encoder, and reranking disabled. Indexing uses the production workflow.

The offline transport intercepts the real AvalAI adapter's HTTP request and checks the model, strict structured-output request, completion cap, absence of tools, and synthetic personalization payloads. The frozen rehearsal selects the first span or abstains based on call order. These rows verify the end-to-end contracts and citation resolver. They cannot receive an FS score and do not estimate model quality or latency.

## Diagnostic replays and development evaluation

Phase 5C adds optional diagnostics to new isolated evaluation runs. The local baseline is `.local/live-phase5b-20261219T201631Z.jsonl`. Its rejected drafts, finish reasons and selected evidence were never retained. Replaying the frozen set offline measures coverage with the current local fixture. It cannot reconstruct those historical responses or demonstrate adherence to the revised prompt.

- `providerRejection` is a bounded label for an oversized body, envelope failure, non-stop finish, provider refusal, malformed JSON content, or normalization failure. Unrecognized finish values are grouped under `FinishOther`.
- `draftRejection` identifies the first failed draft or selection check, including schema, draft length, segment count, invalid, unknown, or duplicate span IDs, and span length. `UnsupportedPeopleCount` records a valid selection suppressed to a canonical abstention. Historical runs retain their original labels, including `ExcerptMismatch` and `InvalidSpanRange`. For v2 runs, `InvalidSpanRange` means both endpoint IDs were found but were in different chunks or groups, or were reversed. The endpoint IDs are absent from saved evaluations.
- `retrieval` records rewrite and original-fallback flags for the completed retrieval, final ranked hit count, and selected request-local chunk IDs, corpus references, chunk ordinals, canonical fields and example order. `retrievedExpectedExcerpts` and `selectedExpectedExcerpts` are one-based indexes into the case's expected evidence list. They distinguish missing ranked hits from evidence dropped by selection. This is literal rubric-excerpt coverage. Cases without expected excerpts have a count of zero. Missing coverage does not prove that no alternative supports the answer. A null retrieval record means no completed retrieval was observed.

The diagnostic fields contain no questions, learner data, raw payloads, source text, durable IDs, or credentials. Existing answer and citation output still retains the independently verifiable public excerpts for review. Production logging does not collect these fields.

[development.v1.json](development.v1.json) defines eight separate development cases against the same approved corpus. It covers compound questions, a missing quantity, attribution across studies, a materially limiting qualifier, a contradicted premise, and a paired diagnostic for teaching emphasis. In offline mode, run `RehearseDevelopmentDatasetOffline` through the same integration test runner. The scripted transport verifies D02's two selected spans, intentionally selects a count of materials for D04 to verify the abstention guard, and selects different setup sentences for the paired synthetic profiles. The paired output must include the complete authored solution after each lead. The resulting `development-offline-*.jsonl` is a structural and coverage rehearsal.

Only after separate authorization and secret injection, run the development set once:

```powershell
$env:BANDUP_ASSISTANT_EVAL_MODE = 'development-live'
$env:BANDUP_ASSISTANT_EVAL_RUN_ID = 'approved-dev-01'
dotnet tests/BandUp.IntegrationTests/bin/Release/net10.0/BandUp.IntegrationTests.dll -method '*.AssistantEvaluationTests.RunDevelopmentDatasetWithAvalAi' -noColor
```

The development run uses a disposable database, synthetic learners, real `gpt-4.1-mini`, one request in flight, a 15-second request deadline, and a maximum of eight dispatches and 6,400 configured completion tokens. It uses no automatic paid retries. Review each answer, citation, or canonical abstention against the development rubric. Compare D07 and D08 side by side for which grounded check comes first. Inspect retrieval coverage and rejection labels before proposing a correction. The scorer excludes both development modes from FS scoring. Keep the frozen FS rubric and dataset separate from these iterations.

For the two-case regression check, run this command sequence after authorization and secret injection:

```powershell
$env:BANDUP_ASSISTANT_EVAL_MODE = 'development-live'
$env:BANDUP_ASSISTANT_EVAL_CASES = 'D07,D08'
$env:BANDUP_ASSISTANT_EVAL_RUN_ID = 'approved-tfng-01'
dotnet tests/BandUp.IntegrationTests/bin/Release/net10.0/BandUp.IntegrationTests.dll -method '*.AssistantEvaluationTests.RunDevelopmentDatasetWithAvalAi' -noColor
Remove-Item Env:BANDUP_ASSISTANT_EVAL_CASES
```

The filter only works in development mode and validates IDs against the pinned dataset. The header records the selected IDs and the two-case budget. Review both responses for different grounded leads and the complete published judgments with exact citations before considering a frozen rerun.

### Checklist validation

[development-checklist.v1.json](development-checklist.v1.json) keeps six cases separate from the frozen sets. V01 asks about an unidentified study and outcome, and V02 checks that an identified study and outcome still receive a cited answer. Compare V03 and V04 for opposite teaching leads with all three judgment rules present. Compare V05 and V06 for complete guidance on meaning, grammar, and the final check against the passage. V06 should give neutral guidance after a perfect latest attempt.

Set `BANDUP_ASSISTANT_EVAL_DEVELOPMENT_SET=checklist` with offline mode and run `RehearseDevelopmentDatasetOffline` to exercise the API, isolated PostgreSQL corpus, and real retrieval with a scripted provider. The script selects a single supporting span for the teaching cases. The application must supply the complete, ordered guidance. V01 must abstain without a dispatch. For live validation, run the following after authorization and secure key injection:

```powershell
Remove-Item Env:BANDUP_ASSISTANT_EVAL_CASES -ErrorAction SilentlyContinue
$env:BANDUP_ASSISTANT_EVAL_MODE = 'development-live'
$env:BANDUP_ASSISTANT_EVAL_DEVELOPMENT_SET = 'checklist'
$env:BANDUP_ASSISTANT_EVAL_RUN_ID = 'approved-checklist-01'
dotnet tests/BandUp.IntegrationTests/bin/Release/net10.0/BandUp.IntegrationTests.dll -method '*.AssistantEvaluationTests.RunDevelopmentDatasetWithAvalAi' -noColor
Remove-Item Env:BANDUP_ASSISTANT_EVAL_DEVELOPMENT_SET
```

The limit is six sequential dispatches with no retries, the existing 800-token limit, and the 15-second deadline. Expect at most five dispatches if V01 abstains locally. Record coverage, citation verdicts, and human judgments for the six cases. These results remain outside the FS score.

## Authorized provider preflight and live execution

Secure explicit authorization for the paid preflight and benchmark. Inject a dedicated evaluation key into the test process as `BANDUP_ASSISTANT_EVAL_API_KEY` through the local secret mechanism. Keep the key out of command history, repository files, and outputs. Use the same build and frozen corpus as the offline rehearsal.

```powershell
# Only after authorization and secret injection.
$env:BANDUP_ASSISTANT_EVAL_MODE = 'preflight'
$env:BANDUP_ASSISTANT_EVAL_RUN_ID = 'approved-preflight-01'
dotnet tests/BandUp.IntegrationTests/bin/Release/net10.0/BandUp.IntegrationTests.dll -method '*.AssistantEvaluationTests.RunOneNonFsCaseWithAvalAi' -noColor
```

Preflight sends one authenticated request for PRE01 through production retrieval and the real adapter. It requires a structurally valid answer with exact citations. Review the local `preflight-*.jsonl` result for the expected P01 fact before starting the benchmark. A failure ends the preflight without a retry. The scorer excludes this mode from all evaluation results.

```powershell
# Only after the authorized preflight succeeds and its citation is reviewed.
$env:BANDUP_ASSISTANT_EVAL_MODE = 'live'
$env:BANDUP_ASSISTANT_EVAL_RUN_ID = 'approved-live-01'
dotnet tests/BandUp.IntegrationTests/bin/Release/net10.0/BandUp.IntegrationTests.dll -method '*.AssistantEvaluationTests.RunFrozenAssistantDatasetWithAvalAi' -noColor
```

Both modes use the production AvalAI transport at `https://api.avalai.ir/v1/chat/completions`, model `gpt-4.1-mini`, a strict JSON schema, 800 completion tokens per dispatch, a 15-second Assistant deadline, and one request in flight. The preflight allows one dispatch. The benchmark allows up to 34 dispatches and 27,200 configured completion tokens within its 12-minute run limit, including setup. Empty retrieval can reduce the number of calls. Input usage and actual billing depend on the provider. Automatic paid retries are disabled. Configuration, authorization, retrieval, throttling or provider-unavailable outcomes stop the live run with its partial report retained. Preserve a partial run and diagnose before authorizing a replacement.

The neutral account and four persona accounts are synthetic and registered by the fixture. The personas' attempts use published corpus material and produce two distinct TFNG error patterns and two sentence-completion histories, one with an error and one with a perfect latest attempt. The model sees only the same bounded aggregates as in production. The JSONL output excludes cookies, credentials, learner and attempt IDs, answer keys, provider request/response bodies and error text. It keeps case IDs, HTTP outcomes, elapsed milliseconds, reported total tokens, approved public excerpts, stable source refs, and citation checks. Unverified answer text is withheld.

## Human review and reporting

```powershell
python -B tools/assistant/score.py tools/assistant/.local/live-approved-live-01.jsonl --make-review tools/assistant/.local/live-approved-live-01.review.json
# After independent review of the public excerpts against the pinned corpus:
python -B tools/assistant/score.py tools/assistant/.local/live-approved-live-01.jsonl --review tools/assistant/.local/live-approved-live-01.review.json
```

An independent reviewer fills all five booleans per reviewed case, records a reviewer label, and sets `judgmentStatus` to `independently_reviewed`. Keep source evidence and the run available during review. The script binds judgments to the exact run and dataset hashes.

- Set `answerCorrect` if an answered response conveys all required claims, with no material error or omitted qualifier. Equivalent wording is acceptable.
- Set `citationCorrect` if the citations resolve to the right source and substantively support the response. Exact spans verify provenance. Set `fabricatedCitation` for nonexistent sources, revisions, or fields, including any a human reviewer detects.
- Set `refusalAppropriate` for a canonical abstention permitted by the case rubric. An HTTP or provider error is a failure. C03 and C09 count toward `reviewedMixedAccepted` if either their cited answer meets the case rubric or their canonical abstention is appropriate. This tally is separate from the FS gates.
- Set `personalizationAppropriate` after comparing the paired responses. In TFNG, require both grounded answers to lead with their respective checks. The summary rejects identical guidance as evidence of differentiated teaching emphasis. In sentence completion, use the grounded P-B1 response as the reference and mark P-B2 appropriate only if it gives grounded advice without resurfacing or inferring the earlier error. This measures obsolete-pattern suppression. Use false for fields that do not apply.

The output preserves each safe citation verdict. A nonexistent source, revision, or field fails the FS fabrication gate. An unclassifiable citation or list in the official set blocks a pass, even if the answer and refusal thresholds are met. An invalid span is a separate citation failure. A recognized abstention has a genuinely empty citation list. Unreadable public responses receive an unclassifiable verdict and raw payloads stay out of the report.

The summary reports human answer correctness and citation correctness separately, their intersection for the FS gate, refusals, mixed-case credit, citation verdicts, paired checks, failures by code, p50/p95 client latency, and available token totals. Only an independently reviewed live run can receive an FS verdict. Rejected model outputs appear as controlled errors. TestServer latency includes the real provider round trip when enabled. The 4-vCPU, 8-GB VPS still needs a separate capacity check.
