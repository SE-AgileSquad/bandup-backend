# Paraphrase Trainer frontend integration

Use the signed-in learner's HTTP-only session cookie and `credentials: 'include'` for
cross-origin browser requests. All three routes use `Cache-Control: no-store`. POSTs require
`Content-Type: application/json` and `X-Requested-With: bandup`.

| Route | Request | Success |
|---|---|---|
| `POST /api/me/paraphrase-trainer/sessions` | `{ mode, attemptId?, timeZone?, lessonId? }` | 201 with the session and a Location header. 200 with `status: "Empty"`, null `id`, null timestamps, empty exercises and zero progress when no exercise is available. An empty response is not stored. |
| `GET /api/me/paraphrase-trainer/sessions/{sessionId}` | Session ID | 200 with the current session, unanswered exercises that are still available, and stored feedback for answered exercises. |
| `POST /api/me/paraphrase-trainer/sessions/{sessionId}/answers` | `{ exerciseId, optionId }` and a nonblank `Idempotency-Key` header of up to 100 characters | 200 with `{ answer, status, progress }`. |

### Start or resume

```json
{
  "mode": "ReadingMistakes",
  "attemptId": "01800000-0000-7000-8000-000000000001",
  "timeZone": "Asia/Tehran"
}
```

- `ReadingMistakes` requires an owned, graded attempt ID. Exercises linked directly to
  original incorrect or unanswered questions take priority over exercises from mapped lessons.
  Among direct links, pairs without a review item for the learner come first, then question
  order and pair ID. After the first five are answered, a new session can offer remaining
  direct exercises before previously practiced ones.
- `LessonPractice` requires the ID of an existing published lesson. It selects only eligible
  exercises explicitly linked to that lesson. Exercises without a review item for the learner
  come first, with pair ID breaking ties. Completing a session enrolls newly answered pairs,
  so eligible exercises beyond the first five can appear next. A published lesson with no
  eligible exercises returns `Empty`. The start and recovery responses include `lessonId`
  for this mode, including the empty start response.
- `GeneralPractice` selects exercises without question or lesson links. Exercises without
  a review item come first, then pair ID breaks ties.
- `DueReviews` selects existing paraphrase review items due on or before the server's UTC
  date, ordered by due date then pair ID.

Supply a nonempty `attemptId` only for `ReadingMistakes` and a nonempty `lessonId` only for
`LessonPractice`. For lesson detail, show **Practice** when `hasPracticeExercises` is true
and send `{ "mode": "LessonPractice", "lessonId": "<lesson ID>" }`. Handle `Empty` if
eligibility changed since the detail request. Lesson completion remains a separate action.
From Reading Review or My Mistakes, send `{ "mode": "ReadingMistakes", "attemptId": "<attempt ID>" }`.
This opens practice for the attempt's original mistakes as a group. A related lesson link
can also take the learner to the lesson and its own practice button.

Each session contains at most five distinct pairs. Selection requires complete and
Trainer-approved content, no withdrawal and currently published question/passage and lesson
links when present. The optional `timeZone` still accepts and echoes a valid IANA timezone
(default `UTC`) for compatibility. Paraphrase scheduling and availability always use UTC
regardless of that value. Each session expires 15 minutes after creation.

```json
{
  "id": "01800000-0000-7000-8000-000000000002",
  "mode": "ReadingMistakes",
  "attemptId": "01800000-0000-7000-8000-000000000001",
  "timeZone": "Asia/Tehran",
  "createdAt": "2026-01-05T10:00:00+00:00",
  "expiresAt": "2026-01-05T10:15:00+00:00",
  "status": "Active",
  "exercises": [
    {
      "id": "01800000-0000-7000-8000-000000000003",
      "status": "Pending",
      "sourceSentence": "The museum waived the admission fee on Sundays.",
      "options": [
        { "id": "277f04b1-6175-4e31-bf65-34df5ca37609", "text": "The museum charged less on Sundays." },
        { "id": "670398ce-f9c1-474e-9fd0-baad8330c649", "text": "Visitors paid no admission fee on Sundays." },
        { "id": "d892543d-ca09-45c4-96ec-b24273568717", "text": "The museum was free every day." }
      ],
      "answer": null
    }
  ],
  "progress": { "total": 1, "answered": 0, "correct": 0, "available": 1, "unavailable": 0 }
}
```

Render options in the returned order. Instance IDs and opaque option IDs and order are stable
across refreshes. The server grades the option ID. Pending items contain no answer or
explanation. Answered items expose their stored feedback at `exercises[].answer`.

A withdrawn or archived item, or a due opportunity already consumed in another session,
becomes `Unavailable` with no prompt or options. A session is `Active` while it has a
pending item, and `Completed` once all its items are answered or unavailable. At the deadline
any remaining answerable item becomes `Expired` with no prompt or options, and the session
becomes `Expired`. `available` counts pending items and `unavailable` counts invalidated
items. Completed and expired sessions can still be recovered. Recovery reads the session,
answers, review dates and content eligibility in one PostgreSQL Repeatable Read snapshot.
A concurrent answer appears either as pending or with its committed feedback and progress.

### Submit an option

Send a unique key for the session and this body:

```json
{
  "exerciseId": "01800000-0000-7000-8000-000000000003",
  "optionId": "670398ce-f9c1-474e-9fd0-baad8330c649"
}
```

```json
{
  "answer": {
    "exerciseId": "01800000-0000-7000-8000-000000000003",
    "selectedOptionId": "670398ce-f9c1-474e-9fd0-baad8330c649",
    "correctOptionId": "670398ce-f9c1-474e-9fd0-baad8330c649",
    "isCorrect": true,
    "explanation": "Waived means the fee was removed, and the time condition stays Sundays.",
    "answeredAt": "2026-01-05T10:02:00+00:00",
    "scheduling": { "applied": true, "dueDate": "2026-01-07", "leitnerBox": 2, "streakCorrect": 1 }
  },
  "status": "Completed",
  "progress": { "total": 1, "answered": 1, "correct": 1, "available": 0, "unavailable": 0 }
}
```

The first accepted answer to a pair without a review item enrolls it and applies an immediate
review in ReadingMistakes, GeneralPractice or LessonPractice. Existing pairs retain their
schedule in these modes. Only DueReviews can consume an existing due opportunity.
Unpracticed Reading mistakes are discoverable in My Mistakes even if the learner leaves Review
before answering in Trainer. Paraphrase reviews become
due at midnight UTC and use the shared Leitner intervals of 1, 2, 4, 8 and 16 days. Vocabulary
reviews retain their existing learner-local calendar. A correct answer
moves up one box to the cap, and an incorrect answer resets to box 1 and zero streak.
For extra practice, `scheduling.applied` is false and the other scheduling fields are null.
An answer with `scheduling.applied: true` contributes one event to Dashboard weekly SRS history.
Replaying the answer leaves that count unchanged. History starts when event recording is deployed.

Retry an ambiguous submission with the exact same key, instance and option. That returns the
same `answer` and schedule snapshot after expiry or withdrawal. The outer `status` and
`progress` reflect the current session. A different key for an answered instance, a different
option with the same key, and reuse of a key on a different instance all conflict.

| HTTP | Code | Meaning |
|---|---|---|
| 400 | `VALIDATION_ERROR` | Invalid fields, timezone, CSRF, missing key or option outside the instance |
| 401 | `UNAUTHORIZED` | Authentication is required |
| 404 | `NOT_FOUND` | Inaccessible or unknown session, instance, graded Reading attempt or published lesson |
| 409 | `TRAINER_SESSION_EXPIRED` | The deadline passed before acceptance of a new answer |
| 409 | `TRAINER_EXERCISE_STALE` | Content is no longer eligible or the scheduled opportunity is no longer available |
| 409 | `TRAINER_ANSWER_CONFLICT` | Existing answer or key conflicts with the request |

PostgreSQL serializes writes to a session, then locks the pair and its linked content for
eligibility, then the learner/pair and its review row when scheduling can change. A DueReviews
instance records the due date seen at selection. After the lock, that date must still match
and still be due. Every applied review advances the due date beyond that opportunity, including
on an incorrect answer. The existing unique index permits one review row per learner and pair.
The answer and schedule commit or roll back together.

## Database rollout

Use a database with the existing Trainer migrations applied. The schema includes the tables
below in `vocabulary`. Existing review records and indexes require no backfill.

- `paraphrase_trainer_sessions` stores UUID `id`, `user_id`, optional `attempt_id`, text
  `mode`, `time_zone` (100 characters), and `created_at` and `expires_at` timestamps.
  The user and attempt FKs are restrictive and indexed. Checks validate the mode/attempt
  combination and the deadline.
- `paraphrase_trainer_exercises` stores UUID `id`, `session_id`, `paraphrase_pair_id`,
  integer `position`, and three UUID option IDs: `correct_option_id`, `first_distractor_id`,
  `second_distractor_id`. It also stores `initial_review`, optional `expected_due_date`,
  optional `selected_option_id`, `idempotency_key` (100 characters), `answered_at`,
  `next_due_date`, `leitner_box_after` and `streak_correct_after`. The restrictive pair FK
  is indexed. Uniqueness covers session/position, session/pair and non-null session/key.
  Checks bound position, keep the option IDs distinct, enforce coherent opportunity and
  answer fields, and require a complete schedule snapshot when SRS changes.

The LessonPractice migration adds nullable UUID `lesson_id` to
`vocabulary.paraphrase_trainer_sessions`, with an index and a restrictive foreign key to
`learning.lessons(id)`. The mode check allows LessonPractice, and
`ck_trainer_sessions_lesson` requires `lesson_id` exactly in that mode.
