# Admin paraphrase exercises API

These routes require an active Admin or SuperAdmin. Use the existing session cookie. Mutations
require `Content-Type: application/json` and `X-Requested-With: bandup`. Responses use
`Cache-Control: no-store`. The API returns ProblemDetails for application errors.

| Route | Request | Success |
|---|---|---|
| `GET /api/admin/paraphrase-exercises` | Optional `page`, `pageSize` and `status` (`Draft` or `Approved`) | 200 with `{ items, page, pageSize, totalCount }`. Items are ordered by ID descending and include legacy pairs. Default page size is 20 and the maximum is 100. |
| `GET /api/admin/paraphrase-exercises/{id}` | Pair ID | 200 with the item below. |
| `POST /api/admin/paraphrase-exercises` | Exercise body below | 201 with `{ id }` and a Location header. |
| `PUT /api/admin/paraphrase-exercises/{id}` | Full exercise body | 204. Replaces draft content and its optional links. An omitted or null link clears it. |
| `POST /api/admin/paraphrase-exercises/{id}/approve` | `{ "reviewConfirmed": true }` | 204. Approves the pair and records the Trainer reviewer and time. |
| `POST /api/admin/paraphrase-exercises/{id}/withdraw` | Send `{}` | 204. Records withdrawal from Trainer and retains the pair for Reading Review. |

### Draft input

```json
{
  "sourceSentence": "The museum waived the admission fee on Sundays.",
  "equivalentSentence": "Visitors could enter the museum for free on Sundays.",
  "distractorOne": "Visitors paid a lower admission fee on Sundays.",
  "distractorTwo": "The museum charged no admission fee every day.",
  "exerciseExplanation": "Waived means the fee was removed entirely. Keep the time condition: the statement applies only to Sundays.",
  "questionId": null,
  "lessonId": null
}
```

All five text fields are required. The source and each option are limited to 1,000 characters
and the explanation to 4,000. Text must be nonblank and contain no null characters. Draft
saves trim outer whitespace. The three options must differ after the Reading matcher
normalizes case and whitespace. Optional links must reference existing rows. At approval
the linked question and its passage, and any linked lesson, must all be published.

### List and detail item

```json
{
  "id": "01800000-0000-7000-8000-000000000001",
  "sourceSentence": "The museum waived the admission fee on Sundays.",
  "equivalentSentence": "Visitors could enter the museum for free on Sundays.",
  "distractorOne": "Visitors paid a lower admission fee on Sundays.",
  "distractorTwo": "The museum charged no admission fee every day.",
  "exerciseExplanation": "Waived means the fee was removed entirely. Keep the time condition: the statement applies only to Sundays.",
  "questionId": null,
  "lessonId": null,
  "status": "Approved",
  "createdBy": "01800000-0000-7000-8000-000000000002",
  "trainerApprovedBy": "01800000-0000-7000-8000-000000000003",
  "trainerApprovedAt": "2026-01-05T10:00:00+00:00",
  "trainerWithdrawnBy": null,
  "trainerWithdrawnAt": null,
  "isTrainerEligible": true
}
```

An approved legacy pair has null exercise and Trainer audit fields. It still appears in
Reading Review when linked to its historical question. To prepare a Trainer item from that
material, create a new exercise draft. A legacy draft may be filled out through the edit route.

A human reviewer checks the meaning, qualifiers, numbers and scope of the correct paraphrase,
the plausibility and distinct errors of both distractors, and whether the explanation tells the
learner what to look for next time. Use a separate reviewer in the content workflow. The API
records the confirming account and checks structure, distinctness and publication. Semantic
quality is established by human review.

Trainer eligibility requires complete, Trainer-approved content, no withdrawal and currently
published linked content. Archiving either link makes the exercise ineligible without changing
the archived Reading Review. Approval freezes the prompt, options, explanation and links under
the pair ID. Corrections use a new draft and a new pair ID. Withdrawal is terminal for that ID.
Repeated approval of an eligible item and repeated withdrawal preserve their original audit
values. In future practice, the server can map shuffled session option identifiers to the
immutable option text and grade against `equivalentSentence`. This Admin response contains
the key and should stay in the Admin UI.

| Status | Meaning |
|---|---|
| 400 | Invalid draft fields, unknown association, invalid filter, or CSRF validation failure |
| 401 / 403 | No active session or insufficient role |
| 404 | Unknown pair ID |
| 409 | Ineligible lifecycle transition, missing approval confirmation or metadata, or unpublished links on approval |

## Database rollout

Generate and apply a separate migration before using these routes. The EF model adds nullable
columns with no SQL defaults to `vocabulary.paraphrase_pairs`:

- `distractor_one` and `distractor_two` as `varchar(1000)`, and `exercise_explanation` as `varchar(4000)`.
- `lesson_id`, `trainer_approved_by` and `trainer_withdrawn_by` as UUIDs, with restrictive foreign
  keys to `learning.lessons` and `identity.users` and an index for each foreign key.
- `trainer_approved_at` and `trainer_withdrawn_at` as `timestamptz`.

The three new checks require exercise metadata to be all present or all absent, with a lesson
link only on exercise content. They also require paired actor and time for approval and
withdrawal, exercise content and Approved status for Trainer approval, and Trainer approval
before withdrawal. Existing columns, statuses, IDs and data stay as they are. Existing rows
receive nulls in the new columns and require no backfill.
