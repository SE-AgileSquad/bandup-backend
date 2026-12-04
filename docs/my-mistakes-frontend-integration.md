# My Mistakes frontend integration

Use the signed-in learner's HTTP-only access cookie. Send browser requests with `credentials: 'include'` for separate origins. Responses are private and use `Cache-Control: no-store`. Use the shared [session refresh flow](auth-client-contract.md) on 401.

## List and filter

`GET /api/me/mistakes?page=1&pageSize=20`

The list contains each incorrect or unanswered question from the learner's submitted Reading attempts, including attempts on archived passage versions. A mistake is identified by its `attemptId` and `questionId`. Each occurrence stays in the list after successful practice.

Optional filters combine with AND and apply before pagination:

| Parameter | Values |
| --- | --- |
| `questionType` | `TrueFalseNotGiven`, `SentenceCompletion` |
| `errorPattern` | The [Reading diagnostic code](reading-review-frontend-integration.md#result-and-review) for the original exam outcome, for example `Unanswered`. Incompatible filter combinations yield no matching occurrences. |
| `practiceStatus` | `NotPracticed`, `NeedsPractice`, `AnsweredCorrectly` |
| `page`, `pageSize` | One-based page, default size 20, size clamped to 1–100 |

Results sort by original `submittedAt`, `attemptId`, then `questionId`, all descending. `totalCount` counts all matches before paging. The original classification can be null when the historical inputs do not establish an observed pattern.

```json
{
  "items": [
    {
      "attemptId": "01800000-0000-7000-8000-000000000001",
      "questionId": "01800000-0000-7000-8000-000000000002",
      "passageTitle": "Birds in spring",
      "questionType": "TrueFalseNotGiven",
      "originalErrorPattern": "Unanswered",
      "submittedAt": "2026-01-05T10:07:00+00:00",
      "progress": {
        "status": "NotPracticed",
        "retryCount": 0,
        "correctRetryCount": 0,
        "lastRetriedAt": null
      }
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1
}
```

## Open a question for practice

`GET /api/me/mistakes/{attemptId}/{questionId}` returns 200:

```json
{
  "attemptId": "01800000-0000-7000-8000-000000000001",
  "questionId": "01800000-0000-7000-8000-000000000002",
  "passageId": "01800000-0000-7000-8000-000000000003",
  "passageVersion": 1,
  "passageTitle": "Birds in spring",
  "passageBody": "Birds build nests in spring.",
  "questionType": "TrueFalseNotGiven",
  "prompt": "Birds build nests in spring.",
  "progress": {
    "status": "NotPracticed",
    "retryCount": 0,
    "correctRetryCount": 0,
    "lastRetriedAt": null
  }
}
```

Render the historical text and prompt as the exercise. This response omits the key, accepted variants, explanations and evidence feedback. The existing Reading Review route still serves the original exam result.

## Submit a retry

`POST /api/me/mistakes/{attemptId}/{questionId}/retry` requires `Content-Type: application/json`, `X-Requested-With: bandup` and `Idempotency-Key`. Send a nonblank key up to 100 characters and a nonblank answer up to 500 characters.

```json
{ "selectedAnswer": "False" }
```

200 response:

```json
{
  "retry": {
    "id": "01800000-0000-7000-8000-000000000004",
    "attemptId": "01800000-0000-7000-8000-000000000001",
    "questionId": "01800000-0000-7000-8000-000000000002",
    "selectedAnswer": "False",
    "isCorrect": false,
    "retriedAt": "2026-01-05T10:10:00+00:00",
    "correctAnswer": "True",
    "explanation": "The passage states this directly.",
    "evidenceSentence": "Birds build nests in spring.",
    "unspecifiedPart": null,
    "errorPattern": "TrueAsFalse"
  },
  "progress": {
    "status": "NeedsPractice",
    "retryCount": 1,
    "correctRetryCount": 0,
    "lastRetriedAt": "2026-01-05T10:10:00+00:00"
  },
  "relatedLessonId": null,
  "recommendation": null
}
```

`retry` is stable when the same occurrence, key and exact answer text are replayed. A new intentional submission needs a new key even when the answer repeats. The server grades with the original passage version's key, including accepted Sentence Completion variants. Correct retries have a null `errorPattern`. A Not Given key uses `unspecifiedPart` and a null evidence sentence.

The outer `progress`, `relatedLessonId`, and `recommendation` are live. On a replay they can reflect intervening retries, mapping changes or lesson completion. Incorrect retries can include the [Review recommendation](reading-review-frontend-integration.md#result-and-review), evaluated using the persisted retry time. Practice state considers the latest retry by `retriedAt` descending, then ID descending. `NotPracticed` means no retry, `NeedsPractice` means the latest retry was incorrect, and `AnsweredCorrectly` means the latest retry was correct.

For contextual [Trainer](paraphrase-trainer-frontend-integration.md) practice, start
`ReadingMistakes` with the occurrence's `attemptId`. Trainer selects up to five eligible
exercises for the attempt. My Mistakes remains a way back to
unpracticed Reading mistakes. Trainer's first accepted answer can enroll the paraphrase pair
in SRS and does not change the My Mistakes retry status.

| Status | Meaning |
| --- | --- |
| 400 | Invalid input, filter or missing required mutation header |
| 401 | No valid session |
| 404 | Unknown, non-owned or ineligible attempt/question occurrence |
| 409 | The occurrence and key already have a retry with different answer text, including changes in case or spacing |

Application failures use the shared ProblemDetails contract. For an ambiguous response, retry with the same key and answer.
