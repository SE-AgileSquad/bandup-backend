# Listening V1: admin authoring and learner integration

## Scope and access

Admin and SuperAdmin can manage content under `/api/admin/listening/recordings`.
Ordinary users cannot access these routes. All responses are private/no-store.
The learner interfaces and routes from Listening-V1-Backend-Contract remain unchanged.
V1 supports a single Part (1â€“4), exactly ten scored answer slots, SingleChoice and
SentenceCompletion. Four-Part tests and advanced waveform/Duplicate/Restore are outside V1.

## Identity and lifecycle

`recordingId` identifies the logical recording; `recordingVersionId` identifies one immutable
assessment version. Version numbers start at 1. Route `versionId` always means
`recordingVersionId`, not `recordingId`.

Only Draft versions can change. Published and Archived versions retain their original audio,
questions, keys, explanations and transcript. Archive prevents new attempts while preserving
started attempts, results and review. A prepared-but-not-started attempt cannot start after
archival. Creating a revision copies content into a new Draft, with new answer-slot and
transcript identifiers; verification and final review must be repeated. Repeating revision
creation returns an existing Draft for that logical recording.

Publishing a successor archives the prior Published version in the same transaction.
Publication, archival, revisions, admin edits and learner starts share the logical-recording
transaction lock. There is also a database unique index allowing only one Published version.

## Routes

| Method | Route suffix | Purpose |
|---|---|---|
| GET | (collection) | Paginated list: page, pageSize, search (title contains), status, part |
| POST | (collection) | Create Draft; returns `{ id: recordingVersionId }` |
| GET | /{versionId} | Complete editor details, questions, transcript, audio and readiness |
| PUT | /{versionId} | Replace editable metadata |
| DELETE | /{versionId} | Permanently remove a Draft only |
| GET | /{versionId}/readiness | Current persisted publication blockers by field |
| PUT | /{versionId}/transcript | Replace transcript; send IDs for retained segments, omit IDs for new ones |
| POST | /{versionId}/questions | Add question, key, explanation and evidence together |
| GET | /{versionId}/questions/{answerSlotId} | Read one complete question |
| PUT | /{versionId}/questions/{answerSlotId} | Replace complete question content; invalidates verification |
| DELETE | /{versionId}/questions/{answerSlotId} | Remove Draft question |
| PUT | /{versionId}/questions/{answerSlotId}/verification | `{ "isVerified": true/false }` |
| PUT | /{versionId}/review-confirmation | `{ "confirmed": true/false }` |
| POST | /{versionId}/publish | Recheck readiness and publish atomically |
| POST | /{versionId}/archive | Archive Published version; retry is harmless |
| POST | /{versionId}/revisions | Create/recover Draft successor |
| POST | /{versionId}/audio | Multipart field `file`; upload and validate MP3/M4A |
| GET | /{versionId}/audio/metadata | Metadata of the linked audio |
| GET | /{versionId}/audio | Private admin preview with HTTP byte-range support |
| POST | /{versionId}/audio/{audioAssetId}/retry | Reinspect an upload reservation belonging to this Draft |
| DELETE | /{versionId}/audio | Detach Draft audio and invalidate confirmations |
| POST | /{versionId}/photo | Multipart `file`; optional JPEG/PNG/WebP cover, existing 5 MiB rules |
| GET | /{versionId}/photo | Private admin cover download |
| DELETE | /{versionId}/photo | Detach Draft cover |

Every mutation requires `X-Requested-With: bandup`. Use JSON for ordinary mutations,
including `{}` for DELETE/publish/archive/revisions/retry. Uploads use multipart/form-data;
let the browser set the boundary. The upload-specific CSRF exemption applies only to these
marked media routes and still requires the custom header. It does not exempt other routes.

## Metadata input

```json
{
  "title": "Community radio announcement",
  "part": 2,
  "context": "Listen to a local announcement.",
  "sourceNote": "BandUp team",
  "usageBasis": "Original educational content",
  "coverImageId": null
}
```

Title and Part are required when saving metadata. Source/usage may be incomplete while
Draft but are mandatory at publication. An optional cover reference must identify an
existing managed image. The editor can instead upload its own cover after Draft creation. A non-null coverImageId
in the learner catalog/preparation refers to the authenticated route
`GET /api/listening/recordings/{recordingVersionId}/photo`; Draft and Archived catalog
covers are unavailable there.

## Complete question inputs

```json
{
  "number": 1,
  "type": "SingleChoice",
  "prompt": "What time does the festival start?",
  "options": [
    { "id": "20000000-0000-4000-8000-000000000001", "text": "9 AM" },
    { "id": "20000000-0000-4000-8000-000000000002", "text": "10 AM" },
    { "id": "20000000-0000-4000-8000-000000000003", "text": "11 AM" }
  ],
  "correctOptionId": "20000000-0000-4000-8000-000000000002",
  "wordLimit": null,
  "acceptedAnswers": [],
  "explanation": "The gates open at nine but the festival starts at ten.",
  "evidence": { "startMs": 15000, "endMs": 22000 }
}
```

```json
{
  "number": 2,
  "type": "SentenceCompletion",
  "prompt": "Parking costs Â£___ for the whole day.",
  "options": [],
  "correctOptionId": null,
  "wordLimit": { "maxWords": 0, "maxNumbers": 1 },
  "acceptedAnswers": ["3"],
  "explanation": "All-day parking costs three pounds.",
  "evidence": { "startMs": 31000, "endMs": 38000 }
}
```

Create returns `answerSlotId`. Preserve option UUIDs while editing existing options; empty
option IDs are assigned by the server, so reload the returned question before selecting
its correct option. The first accepted string is the canonical Review answer. Keys are
checked using the same Domain normalizer and independent word/number limits used by the
learner grader. Duplicate normalized keys, incompatible answer types and invalid evidence
block verification/publication. Drafts may hold incomplete keys and explanations.

Question numbers must be unique within the version and in 1â€“10. IDs are server-owned and
cannot be moved between versions. Content edits invalidate that question's verification;
Transcript/audio edits invalidate all question verifications. Any editor mutation invalidates
final review. Verification is separate from saving and must be repeated after changes.

## Transcript

```json
{
  "segments": [
    { "id": null, "order": 1, "text": "The festival starts at ten.", "startMs": 15000, "endMs": 22000 }
  ]
}
```

Times are integer milliseconds with half-open intervals `[startMs,endMs)`. Orders and
retained segment IDs must be unique. Text must be non-empty; segments cannot overlap or
run backward. Gaps are allowed. Publication additionally checks all ends against the actual
audio duration. Every question's evidence must intersect at least one segment.

## Audio processing and storage

Audio is uploaded as a private authenticated Cloudinary video-resource asset (audio-only),
using the existing `Cloudinary:CloudName`, `Cloudinary:ApiKey`, `Cloudinary:ApiSecret` secrets.
No Cloudinary credentials or storage keys are returned by the API. Upload limits are
30,000,000 bytes and 900,000 milliseconds. Format, playable size and duration are checked
against provider-decoded metadata, not client-supplied duration or MIME type.

The upload reserves metadata durably in PostgreSQL before contacting storage. V1 performs
provider ingestion/validation during the request and normally returns Ready. A failed
upload returns its reservation as Failed (HTTP 200); check `status` before showing success.
The old linked audio is preserved on failure. Retry checks the staged provider asset again;
if no bytes reached storage, the administrator must re-upload. Reinspection explicitly requests
`media_metadata` and checks decoded audio/video tracks; an empty video metadata object is
valid for audio-only assets. See the [provider resource metadata contract](https://cloudinary.com/documentation/admin_api#get_the_details_of_a_single_resource). A cancelled/crashed request
can leave Processing metadata; periodic maintenance reconciles stale Processing assets.

New successful audio attachment invalidates transcript/evidence verification. Old audio is
never overwritten. Maintenance retries storage deletion of unreferenced assets after 24
hours; referenced versions and learner attempts protect audio from cleanup. API and Worker
must both deploy the updated Infrastructure assembly.

Learners continue to receive audio only through their authorized attempt route; private
storage URLs are not exposed. The normal exam UI controls forward playback. Review permits
seeking and replay. HTTP Range support is not a DRM guarantee against replay by an authorized
client. Metadata-only HEAD is available before Start; audio bytes require an active or
submitted owned attempt.

## Publication checks and errors

Readiness and publish both inspect current content: Ready audio, valid timed Transcript,
ten questions numbered 1â€“10, all keys/explanations/evidence valid and verified, source,
usage basis and final administrator review. Publication returns 400 with field-specific
ProblemDetails errors for blockers. Closed-version mutations return 409, missing resources
404, unauthenticated callers 401, ordinary users 403 and unavailable audio storage 502 on reads.

## Migrations and existing learner demo data

`AddListeningAdminContent` adds recordings, questions, transcript_segments and audio_assets.
A separate `AddListeningContentReferences` migration links learner attempts to their concrete
recording/audio/question identities. This separation provides an import milestone for old
prototype databases. Existing
learner migrations are preserved. No migration is automatically applied to the user's DB.

The old learner fixture stored no real content rows. An existing database with such attempts
cannot satisfy the new foreign keys until matching content is imported or the team explicitly
removes disposable demo attempts. The migration must not invent historical keys or silently
delete attempts. Applying the references migration with unmatched rows fails transactionally and preserves data.
For that transition, migrate only through `AddListeningAdminContent`, import the exact old
fixture content with matching IDs, then apply `AddListeningContentReferences`. Never invent
answer keys or delete real learner history merely to satisfy constraints.
Coordinate this one-time transition with the learner developer before updating a shared DB.
Fresh databases and normal persisted content do not require this transition.

## Integration acceptance

Automated real-reader tests build/publish content through Admin, prepare/start a learner
attempt, save seven correct and two incorrect answers, leave one unanswered, submit 7/10,
then publish a successor and verify the original result, transcript and ranged audio remain
available. Storage operations are deterministic test doubles; a real Cloudinary account
smoke test is still needed in the deployment environment.
