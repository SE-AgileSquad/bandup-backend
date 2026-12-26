# BandUp Listening V1 — Shared Backend Contract

**Coordination card:** LST-00  
**Implementation owners:** Admin Backend and Learner Backend

This document defines the shared implementation baseline for Listening V1. Both developers should use the same content model, grading rules, recording version identifiers and audio access contract. The Admin developer produces and publishes Listening content. The Learner developer uses that content to run attempts, grade answers and provide evidence-based review.

## 1. Scope and ownership

The first delivery is one complete Listening Part with exactly ten scored answer slots. A recording belongs to Part 1, 2, 3 or 4. The supported question types are Multiple Choice (One Answer), represented by `SingleChoice`, and Sentence Completion, represented by `SentenceCompletion`. Each correct answer earns one mark. Results are reported as a raw score out of ten.

| Area | Owner |
|---|---|
| Recording metadata, listing, draft editing and publication | Admin Backend |
| Audio upload, storage, processing, metadata and infrastructure read adapter | Admin Backend |
| Timestamped transcript, questions, answer keys and evidence ranges | Admin Backend |
| Shared content read interfaces and test fixture | Both developers define the contract, Admin Backend implements the real content reader |
| Learner catalog, attempt lifecycle, timing and audio authorization | Learner Backend |
| Answer autosave, grading, final submission, results, review and history | Learner Backend |
| Integration acceptance | Both developers |

Advanced waveform editing, full Duplicate/Restore workflows, additional question families and complete four-Part tests are subsequent milestones. They can extend the version and answer-slot model established here.

## 2. Recording and version identity

Each recording has a logical identity (`recordingId`) and a concrete content version identity (`recordingVersionId`). A version starts at 1. The pair `(recordingId, version)` is unique. Every learner attempt references a concrete `recordingVersionId`.

| Field | Type | Meaning |
|---|---|---|
| `recordingId` | UUID | Logical identity shared by versions |
| `recordingVersionId` | UUID | Unique identity of this specific content version |
| `version` | integer | Version number, starting at 1 |
| `title` | string | Recording title |
| `part` | integer | IELTS Part, from 1 through 4 |
| `context` | string or null | Instructions or context visible before the attempt |
| `sourceNote` | string | Content provenance, managed by Admin |
| `usageBasis` | string or null | Permission or usage basis, required for publication |
| `coverImageId` | UUID or null | Optional cover image |
| `status` | enum | `Draft`, `Published`, `Archived` |
| `audioAssetId` | UUID or null | Audio asset linked to the version, required for publication |
| `publishedAt` | UTC timestamp or null | Publication time |

Publication establishes the immutable assessment content for that version, including its audio, transcript, question order, options, keys and explanations. Archive changes its availability for new attempts. Historical attempts continue to use their original content.

| Version status | Create or start a new attempt | Continue an already started attempt | Read a submitted attempt and its review |
|---|---|---|---|
| Draft | Denied | Unavailable | Unavailable |
| Published | Allowed | Allowed | Allowed |
| Archived | Denied | Allowed | Allowed |

At most one version of a logical recording is Published at a time. When a successor is published, the previous published version is archived within the same transaction. An attempt prepared before archival may start only if its version is still Published when Start is accepted. Audio assets referenced by older assessment versions must be retained for their attempts and reviews.

## 3. Shared question contract

Every scored question is identified by an immutable `answerSlotId` within its recording version. Published questions have unique slot identifiers and sequential display numbers from 1 through 10. Admin assigns stable identifiers to selectable options. Array order determines option display order.

### 3.1 Multiple Choice (One Answer)

Type discriminator `SingleChoice`.

```json
{
  "answerSlotId": "10000000-0000-4000-8000-000000000001",
  "number": 1,
  "type": "SingleChoice",
  "prompt": "What time does the festival start?",
  "options": [
    { "id": "20000000-0000-4000-8000-000000000001", "text": "9 AM" },
    { "id": "20000000-0000-4000-8000-000000000002", "text": "10 AM" },
    { "id": "20000000-0000-4000-8000-000000000003", "text": "11 AM" }
  ],
  "correctOptionId": "20000000-0000-4000-8000-000000000002",
  "explanation": "The gates open at 9 AM, but the festival starts at 10 AM.",
  "evidence": { "startMs": 15000, "endMs": 22000 },
  "isVerified": true
}
```

Admin validates three or four options with unique IDs, non-empty text and exactly one correct option belonging to this question. Learner submissions use the selected option UUID. Grading compares that UUID to `correctOptionId`.

### 3.2 Sentence Completion

Type discriminator `SentenceCompletion`.

```json
{
  "answerSlotId": "10000000-0000-4000-8000-000000000002",
  "number": 2,
  "type": "SentenceCompletion",
  "prompt": "Parking costs £___ for the whole day.",
  "wordLimit": { "maxWords": 0, "maxNumbers": 1 },
  "acceptedAnswers": ["3"],
  "explanation": "The announcement says day-long parking costs three pounds.",
  "evidence": { "startMs": 31000, "endMs": 38000 },
  "isVerified": true
}
```

Each sentence contains exactly one blank, represented by `___`. The answer key is a non-empty ordered list of accepted strings. Its first entry is the canonical answer displayed during Review. `wordLimit.maxWords` supports 0 through 3 and `maxNumbers` supports 0 through 1. At least one of these limits must be positive. The question instruction is generated from these counts so it remains consistent with grading.

### 3.3 Shared grading rules

Both sides must use the same Domain logic when validating accepted answers and grading learner responses.

- Normalize text by trimming leading and trailing whitespace, replacing each consecutive whitespace run with a single space and comparing with ordinal case-insensitive equality.
- Preserve spelling, punctuation and units. Alternative spellings or formats are permitted through explicitly configured accepted answers.
- Count whitespace-separated tokens. For V1, a numeric token consists of digits with optional internal separators such as a decimal point, comma, colon, slash or hyphen. Other non-empty tokens count as words. A hyphenated word counts as one word.
- Enforce `maxWords` and `maxNumbers` independently. When both limits are positive, a response can contain either kind of token or a combination within those limits.
- Validate every configured accepted answer against the same rules before publication. Duplicate normalized keys are unnecessary.
- A blank or whitespace-only learner response is `Unanswered`. A non-empty response with the wrong answer, spelling or count is `Incorrect`. A matching accepted answer within the limits is `Correct`.

| Expected answer / rule | Submitted answer | Result |
|---|---|---|
| `library`, maximum one word | ` Library ` | Correct |
| `library`, maximum one word | `libary` | Incorrect |
| `3`, maximum one number, zero words | `3` | Correct |
| `3`, maximum one number, zero words | `three` | Incorrect |
| `3`, maximum one number, zero words, pound sign supplied in the prompt | `£3` | Incorrect |
| Any valid question | Empty text or an unselected option | Unanswered |

An over-limit text answer may be saved while the attempt is open and receives an Incorrect result during grading. Transport validation separately rejects malformed answers and unknown identifiers.

## 4. Timestamped transcript and audio evidence

The transcript and evidence refer to the audio asset attached to the same recording version. All time offsets are integer milliseconds from the start of the actual recording.

```json
{
  "id": "30000000-0000-4000-8000-000000000001",
  "order": 1,
  "text": "The gates open at nine, but the festival starts at ten.",
  "startMs": 15000,
  "endMs": 22000
}
```

```json
{
  "startMs": 15000,
  "endMs": 22000
}
```

The valid interval is `[startMs, endMs)`, with `0 <= startMs < endMs <= durationMs`. Transcript segments have stable identifiers, ordered start times, non-empty text and no overlapping intervals in V1. Gaps for silence are valid. Each question must have one valid evidence interval intersecting at least one transcript segment. An evidence interval can span several segments.

During Review, the Learner side returns the evidence interval and IDs of every intersecting segment. The UI can replay that range and highlight the matching transcript text. Replacing audio on a Draft requires the relevant timing and evidence to be reviewed again. Editing a question, answer key or evidence invalidates that question's previous verification.

## 5. Audio asset contract

The Admin developer owns audio ingestion and the read adapter. PostgreSQL holds audio metadata and lifecycle state. Audio bytes are kept in private media storage.

```json
{
  "audioAssetId": "40000000-0000-4000-8000-000000000001",
  "contentType": "audio/mpeg",
  "sizeBytes": 4200000,
  "durationMs": 310000,
  "status": "Ready"
}
```

| Field | Meaning |
|---|---|
| `audioAssetId` | Immutable ID used to read the asset |
| `contentType` | MIME type of the bytes served to the player |
| `sizeBytes` | Actual size of the playable asset in bytes |
| `durationMs` | Actual duration of the playable asset |
| `status` | `Processing`, `Ready` or `Failed` |

Admin validates MP3/M4A uploads with the limits in the design, up to 30 MB (30,000,000 bytes for the V1 contract) and 15 minutes. Metadata should be derived from the validated asset. The audio adapter must support reading a byte range of a Ready asset and expose the corresponding content length and type. Ownership checks belong to the calling use case. Storage credentials and private storage keys stay within Infrastructure.

The Learner API exposes a stable authenticated audio route tied to the attempt. It supports HTTP byte-range requests (`206 Partial Content` for valid partial reads, `416` for invalid ranges) so the Review player can seek to the evidence timestamps. An authorized `HEAD` request can check readiness and metadata while the attempt is Ready. Audio response bodies are available during an active attempt and after submission.

## 6. Shared Application interfaces

Place shared Listening types under `BandUp.Domain.Listening` and `BandUp.Application.Features.Listening`, following the existing Clean Architecture structure. The Admin developer owns the content storage implementation in Infrastructure. The Learner developer consumes the Application-facing interfaces.

The following C# declarations define the integration boundary. Use the existing Application `PageRequest` and `PagedResult<T>` types. Asynchronous operations accept a `CancellationToken` and lookups use nullable results for missing content.

### `IListeningContentReader`

```csharp
public interface IListeningContentReader
{
    Task<PagedResult<ListeningRecordingSummary>> ListPublishedAsync(
        PageRequest page, int? part, CancellationToken cancellationToken);

    Task<ListeningRecordingDefinition?> GetPublishedAsync(
        Guid versionId, CancellationToken cancellationToken);

    Task<ListeningRecordingDefinition?> GetPublishedForStartAsync(
        Guid versionId, CancellationToken cancellationToken);

    Task<ListeningRecordingDefinition?> GetVersionAsync(
        Guid versionId, CancellationToken cancellationToken);
}
```

| Operation | Return / contract |
|---|---|
| `ListPublishedAsync(page, part, cancellationToken)` | Paginated published recording summaries with IDs, title, part, cover reference, duration and question count |
| `GetPublishedAsync(versionId, cancellationToken)` | The published recording definition, or no result if unavailable |
| `GetPublishedForStartAsync(versionId, cancellationToken)` | The same definition after checking Published status under the recording lock within the caller's transaction |
| `GetVersionAsync(versionId, cancellationToken)` | The exact Published or Archived version, including its audio, transcript, questions, keys and evidence, for an authorized attempt |

The shared read models use these signatures. They are Application projections. Learner handlers construct dedicated response DTOs before returning HTTP data.

```csharp
public enum ListeningRecordingStatus { Draft, Published, Archived }
public enum ListeningQuestionType { SingleChoice, SentenceCompletion }
public enum ListeningAudioStatus { Processing, Ready, Failed }

public sealed record ListeningRecordingSummary(
    Guid RecordingId, Guid RecordingVersionId, string Title, int Part,
    Guid? CoverImageId, int DurationMs, int QuestionCount);

public sealed record ListeningRecordingDefinition(
    Guid RecordingId, Guid RecordingVersionId, int Version,
    string Title, int Part, string? Context, string SourceNote,
    string UsageBasis, Guid? CoverImageId, ListeningRecordingStatus Status,
    DateTimeOffset PublishedAt, ListeningAudioMetadata Audio,
    IReadOnlyList<ListeningTranscriptSegment> Transcript,
    IReadOnlyList<ListeningQuestionDefinition> Questions);

public sealed record ListeningAudioMetadata(
    Guid AudioAssetId, string ContentType, long SizeBytes,
    int DurationMs, ListeningAudioStatus Status);

public sealed record ListeningTranscriptSegment(
    Guid Id, int Order, string Text, int StartMs, int EndMs);

public sealed record ListeningEvidenceRange(int StartMs, int EndMs);
public sealed record ListeningQuestionOption(Guid Id, string Text);
public sealed record ListeningWordLimit(int MaxWords, int MaxNumbers);

public sealed record ListeningQuestionDefinition(
    Guid AnswerSlotId, int Number, ListeningQuestionType Type,
    string Prompt, IReadOnlyList<ListeningQuestionOption> Options,
    Guid? CorrectOptionId, ListeningWordLimit? WordLimit,
    IReadOnlyList<string> AcceptedAnswers, string Explanation,
    ListeningEvidenceRange Evidence, bool IsVerified);
```

For `SingleChoice`, `Options` is populated, `CorrectOptionId` is non-null, `WordLimit` is null and `AcceptedAnswers` is empty. For `SentenceCompletion`, `Options` is empty, `CorrectOptionId` is null, `WordLimit` is non-null and `AcceptedAnswers` is populated. Published and archived definitions have Ready audio, valid evidence and a publication timestamp. Draft persistence may contain incomplete content.

### `IListeningAudioReader`

```csharp
public interface IListeningAudioReader
{
    Task<ListeningAudioMetadata?> GetMetadataAsync(
        Guid audioAssetId, CancellationToken cancellationToken);

    Task<Stream> OpenReadAsync(
        Guid audioAssetId, long byteOffset, long byteLength,
        CancellationToken cancellationToken);
}
```

| Operation | Return / contract |
|---|---|
| `GetMetadataAsync(audioAssetId, cancellationToken)` | Audio metadata for the exact asset, or no result if absent |
| `OpenReadAsync(audioAssetId, byteOffset, byteLength, cancellationToken)` | Readable stream for the requested bytes of that Ready asset |

The adapter exposes data and streams without ASP.NET HTTP types. The API layer owns HTTP status codes, range handling and response headers. A full stream read uses an offset of zero and the actual asset size.

### Visibility of response data

| Information | Catalog / preparation | In-progress attempt | Submitted review |
|---|---|---|---|
| Title, context, Part, duration and question count | Yes | Yes | Yes |
| Question ID, number, prompt, type, options and answer limits | Yes | Yes | Yes |
| Learner's saved answers | — | Yes | Yes |
| Correct option ID / accepted answers | — | — | Yes |
| Explanation, transcript and evidence timestamps | — | — | Yes |

Access to review-only data requires a finalized attempt belonging to the authenticated user. Admin previews use the existing Admin authorization policy. Test preview and Review preview follow the same respective data shapes.

## 7. Learner attempt contract

Learner Backend owns attempt persistence, response validation, grading and authorization.

### Lifecycle and timing

| Status | Meaning |
|---|---|
| `Ready` | Attempt prepared; awaiting Start |
| `InProgress` | Started; accepts answers until its deadline |
| `Submitted` | Final result persisted; review available |

Attempt preparation returns an existing open attempt for the same user and recording version when one exists. Start verifies that the version is Published, records `startedAt` and sets `deadlineAt`. Repeating Start retains the original timestamps. The V1 deadline is the recording duration plus 30 seconds for final answers, with the additional time configurable. Preparation is untimed.

During an active attempt, the server supplies the current time, start time, deadline and saved answers. The playback position can be derived from elapsed time since Start, clamped to the audio duration. The normal exam player provides one forward playback. Review supports replay and seeking.

When a deadline elapses, the status response exposes expiration and the UI requests final submission. Returning to an expired open attempt also triggers finalization. Late answer updates are rejected. Finalization uses the last persisted answers and records whether submission was manual or caused by the deadline. The attempt row is locked during answer writes and submission to preserve a consistent result under concurrent requests.

### HTTP routes

All learner routes use the existing cookie-based authentication. State-changing JSON requests include `X-Requested-With: bandup` and `Content-Type: application/json` in accordance with BandUp's CSRF contract.

| Method | Path | Purpose |
|---|---|---|
| GET | `/api/listening/recordings` | Published catalog |
| GET | `/api/listening/recordings/{versionId}` | Preparation data |
| POST | `/api/listening/attempts` | Prepare or recover an open attempt |
| GET | `/api/listening/attempts/{id}` | Attempt state, timing and saved answers |
| POST | `/api/listening/attempts/{id}/start` | Start the attempt |
| HEAD | `/api/listening/attempts/{id}/audio` | Authorized readiness and audio metadata check |
| GET | `/api/listening/attempts/{id}/audio` | Authorized audio playback |
| PUT | `/api/listening/attempts/{id}/answers/{answerSlotId}` | Save or clear one answer |
| POST | `/api/listening/attempts/{id}/submit` | Finalize and grade the attempt |
| GET | `/api/listening/attempts/{id}/result` | Final score and outcome counts |
| GET | `/api/listening/attempts/{id}/review` | Complete evidence-based review |
| GET | `/api/listening/attempts` | Learner's attempt history |

Prepare an attempt with the following content.

```json
{ "recordingVersionId": "50000000-0000-4000-8000-000000000001" }
```

Save a Multiple Choice answer.

```json
{ "selectedOptionId": "20000000-0000-4000-8000-000000000002", "text": null }
```

Save a Sentence Completion answer.

```json
{ "selectedOptionId": null, "text": "3" }
```

Clear either type of answer by sending both properties as `null`. The backend validates the answer type, option membership and slot ownership before persisting it. The client waits for pending saves to complete before manual submission. Submit uses an empty JSON object (`{}`) and returns the same committed result on retry, without recalculating it from a newer content version.

### Suggested result shape

```json
{
  "attemptId": "60000000-0000-4000-8000-000000000001",
  "recordingVersionId": "50000000-0000-4000-8000-000000000001",
  "status": "Submitted",
  "rawScore": 7,
  "totalQuestions": 10,
  "correctCount": 7,
  "incorrectCount": 2,
  "unansweredCount": 1,
  "submissionReason": "Manual"
}
```

Review additionally returns the original transcript and question-level outcomes, submitted answers, keys, explanations, evidence intervals and matching transcript segment IDs. All counts are mutually exclusive and sum to `totalQuestions`.

Use the existing BandUp ProblemDetails error format. Authentication failure returns 401. Missing or foreign-owned learner resources return 404. Malformed input returns 400. Closed attempts, unavailable start versions and invalid lifecycle transitions return 409.

## 8. Admin publication and persistence responsibilities

The Admin developer provides the complete published content described in this contract. The API must recompute publication readiness against current persisted content. The eight checks are ready audio, valid timed transcript, ten scored slots, verified keys, valid evidence, source note, usage basis and final administrator review. Each question key and explanation must pass verification. Changes affecting verified content invalidate its confirmation before publication. Publication is atomic and serialized per recording logical identity.

Suggested Admin-owned tables use the `listening` schema and include `recordings` (one row per content version), `audio_assets`, `transcript_segments` and `questions`, together with the version, option and answer-key persistence required by the content model. The logical recording ID and question IDs from this contract are the stable integration boundary.

Learner Backend owns `listening.attempts` and `listening.attempt_answers`. The attempt has a foreign key to the concrete recording version, and answers reference the scoreable slots of that version. A unique constraint on `(attempt_id, answer_slot_id)` prevents duplicate answer rows. Preserve referenced historical versions and assets.

Admin supplies the shared content schema migration first. Learner adds its dependent migrations afterward. Both developers coordinate changes to the common `BandUpDbContext`, migration snapshot, DI registrations and public interfaces before merging concurrent work. The existing Admin policy, session authentication, Command/Query dispatcher, transaction pipeline and PostgreSQL persistence conventions apply.

## 9. Integration fixture and completion criteria

Use one consistent sample recording, such as **Community radio announcement**, with ten scored answer slots across the two supported types. The single-choice example in Section 3 contrasts gates opening at 9 AM with the festival starting at 10 AM. The completion example expects `3` for the cost of parking. The sample audio and transcript must actually support those keys and evidence ranges.

- [ ] Admin publishes the sample recording through the normal Admin API.
- [ ] Learner retrieves that exact published version from the catalog.
- [ ] Learner prepares, starts and resumes an attempt with saved answers.
- [ ] Seven answers are correct, two answers are incorrect, and one question is unanswered.
- [ ] Submission returns 7/10 with correct outcome counts; repeating Submit returns the same result.
- [ ] Review returns the original questions, keys, explanations, transcript and evidence ranges.
- [ ] Authorized audio playback can reach the relevant evidence interval.
- [ ] Archiving the recording removes it from new attempts while preserving the previous result and review.
- [ ] Each learner can access only their own attempt data and associated audio.
- [ ] Publication, grading, concurrency and ownership checks are covered by the respective backend tests.

**LST-00 is complete when both developers acknowledge this document and agree to the shared interfaces, data types, grading semantics and migration order.** Learner development can begin immediately against a fixture implementing the same contract. The shared acceptance test above closes the integration milestone once the real Admin implementation is connected.
