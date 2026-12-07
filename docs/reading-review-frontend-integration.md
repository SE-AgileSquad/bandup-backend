# Reading to Review frontend integration

## Requests and authentication

Use the signed-in learner's HTTP-only access cookie. Send browser requests with `credentials: 'include'` when the frontend and API are on separate origins. The frontend origin must be allowed by API CORS and the browser's cookie policy must permit the request. For JSON mutations, send `Content-Type: application/json` and `X-Requested-With: bandup`. For Submit also send `Idempotency-Key`. Use the shared [session refresh flow](auth-client-contract.md) on `401`, retrying once after refresh and keeping unsent answers on the device if sign-in is required.

## Resume the learning journey

After refresh or sign-in, reopen an in-progress attempt by `attemptId` to restore saved answers
and the server deadline. Reopen a graded attempt through its result route. Scores and diagnostics
come from the original submission; lesson recommendations can change as the learner completes
lessons. Reopen a Trainer session by its returned session ID to recover pending options and
accepted feedback without creating another session. Keep IDs and retry keys scoped to the signed-in
learner, and discard that state when switching accounts.

Use the attempt and question IDs from My Mistakes to reopen a retry after leaving Review.
Trainer's `ReadingMistakes` mode uses the original attempt's errors, including errors already
corrected in My Mistakes. A Trainer answer can enroll a paraphrase for review without marking a
Reading mistake as corrected or changing the exam result. Reload the appropriate lists and
Dashboard data after mutations as described in the [Dashboard integration guide](dashboard/frontend-integration.md).

## Implemented endpoints

| Request | Successful response |
| --- | --- |
| `GET /api/reading/passages?page=1&pageSize=20` | `200` with `{ items, page, pageSize, totalCount }`. Each item has `id`, `title`, `version`, `publishedAt`, and `questionCount`. |
| `GET /api/reading/passages/{passageId}` | `200` with `id`, `title`, `body`, `version`, `publishedAt`, and `questions`. Each question has `id`, `type`, `prompt`, `sortOrder`, and nullable `relatedLessonId`. Both Reading routes expose published passages only. This detail returns `404` for a draft, archived, or unknown ID. |
| `POST /api/attempts` with `{ "passageId": "…" }` | `201` with a new attempt state and `Location`, or `200` with the existing attempt state while that learner can still answer. The passage must be published. |
| `GET /api/attempts/{attemptId}` | `200` with attempt state. |
| `PUT /api/attempts/{attemptId}/answers/{questionId}` with `{ "selectedAnswer": "…" }` | `200` with the updated attempt state. |
| `POST /api/attempts/{attemptId}/submit` with `Idempotency-Key` and optional `{ "answers": [{ "questionId": "…", "selectedAnswer": "…" }] }` | `200` with the result below. Send `{}` to submit the answers already saved on the server. |
| `GET /api/attempts/{attemptId}/result` | `200` with the same result shape for a submitted attempt. Use the attempt ID to reopen Review after refresh or sign-in. |
| `GET /api/attempts/summary` | `200` with an array of `{ passageId, state, attemptId, remainingSeconds, rawScore, totalQuestions, approxBand, submittedAt }`. `InProgress` takes precedence over `Completed` per passage. A missing row means there is no running or graded attempt. |
| `GET /api/attempts?page=1&pageSize=20` | `200` with a paged history of submitted attempts, newest first. Items contain `attemptId`, `passageId`, `passageTitle`, `submittedAt`, `rawScore`, `totalQuestions`, and `approxBand`. |
| `GET /api/lessons?page=1&pageSize=20` | `200` with a paged list of published lessons, optionally filtered by `questionType`. Items contain `id`, `title`, `questionType`, `sortOrder`, `isCompleted`, and nullable `completedAt` for the signed-in learner. |
| `GET /api/lessons/{lessonId}` | `200` for a published lesson with `id`, `title`, `body`, `questionType`, `sortOrder`, `isCompleted`, nullable `completedAt`, `hasPracticeExercises`, and `examples` containing `evidenceSentence`, `paraphrase`, and `sortOrder`. Unavailable lessons return `404`. |

### Attempt state, saving and submission

- Attempt state has `id`, `passageId`, `status`, `startedAt`, `expiresAt`, `serverNow`, `remainingSeconds`, `isExpired`, and `answers: [{ questionId, selectedAnswer }]`. Status values are `InProgress`, `Submitted`, and `Expired`. Reading and attempt-state responses omit grading and review fields.
- The server sets a 20-minute deadline and accepts answers through the following 10-second grace period, inclusive. `isExpired` becomes true at the deadline, so during grace it can be true while `status` is still `InProgress`. After grace, a due attempt is closed when the server handles a relevant start, submit, or read. Saved answers are graded with the deadline as `submittedAt`. An attempt with no saved answers after grace has no result. A manual submission within the allowed time can score zero with every question blank.
- Save replaces the answer for that question. A null, empty, or whitespace-only value removes it. Submit merges its optional final answers the same way. An omitted question keeps its saved answer. Send null explicitly if a final submission must clear an earlier save. The API accepts answer strings of up to 500 characters. A question outside the attempt's passage returns `400`. A save after submission or grace returns `409`.
- Use one unique, nonempty `Idempotency-Key` of at most 100 characters per intended submission. Keep the same key and payload across retries. A successful manual submit replays with the same key. A different key for that submitted attempt returns `409 ATTEMPT_ALREADY_SUBMITTED`. Reusing a key for another open attempt is rejected. If the server already closed and graded the attempt without a key, a later valid submit can retrieve that result. A request past grace cannot add new answers.
- Result is owner-only. An unknown or another learner's attempt returns `404`. An open attempt returns `409 ATTEMPT_NOT_SUBMITTED`. After an expiry without a result the response is `409 ATTEMPT_EXPIRED`. On an ambiguous submit response or a deadline conflict, check Result before offering another sitting.

### Result and Review

`rawScore / totalQuestions` is the stored count of correct answers over all graded questions. Incorrect and unanswered questions both score zero. Use `errorPattern === 'Unanswered'` for Unanswered, then `isCorrect` to distinguish Correct from Incorrect for answered questions. Grading ignores letter case and surrounding or repeated whitespace, and Sentence Completion can accept approved variants. `correctAnswer` is the canonical key. If shown, label `approxBand` as an estimate.

The result includes `passageBody` and `passageVersion` for its exact `passageId`, including after that version is archived or superseded. The response includes the approved explanation and either an evidence sentence or the information missing from the passage for a Not Given key. Lesson mappings, completion and approved paraphrase pairs are read live. Historical grades and observable error patterns remain tied to the original attempt.

On every question row, including a correct answer, `relatedLessonId` opens the Published lesson explicitly linked to that question by the admin. The lesson must have the same question type. An absent, Draft or Archived link returns null; no type-level or error-pattern fallback is used. On incorrect or unanswered rows, an eligible action also includes `recommendation` with `lessonId`, `questionType`, nullable `errorPattern`, `action`, `reasonCode`, and `isCompleted`. The ID agrees with `relatedLessonId`. `Learn` uses `QuestionMapping` for an incomplete lesson; `Review` uses `MistakeAfterCompletion` only when `submittedAt > completedAt`. The recommendation's `errorPattern` is null; the question's diagnostic `errorPattern` remains independent. When no action is eligible, the published contextual link can remain without a recommendation. Completion records a learner action and does not establish mastery. See [question lesson links](question-lesson-links-api.md).

| Added field | Semantics |
| --- | --- |
| `questions[].errorPattern` | Nullable string. Correct grades, including accepted variants, have `null`. TFNG codes put the key first and the selected option second. The six codes are `TrueAsFalse`, `TrueAsNotGiven`, `FalseAsTrue`, `FalseAsNotGiven`, `NotGivenAsTrue`, and `NotGivenAsFalse`. `Unanswered` includes blanks and missing answer rows. `InvalidTfngAnswer` marks a nonempty value outside the three options after normalization. `IncorrectCompletion` marks an incorrect nonblank Sentence Completion response. |
| `questions[].misleadingSentence` | Nullable string containing the optional sentence recorded by the editor. Display it separately from supporting evidence. |
| `questionTypePerformance` | Array of `{ questionType, totalQuestions, correctCount, incorrectAnsweredCount, unansweredCount, accuracyPercent }`. The three counts sum to `totalQuestions`. Accuracy is `100 × correctCount / totalQuestions`, rounded to one decimal place with ties rounded up. Only types represented by graded question slots are returned, in TFNG then Sentence Completion order. A represented type with no correct answers has 0% accuracy. |
| `errorPatterns` | Array of `{ questionType, pattern, count }` with one row per non-null pattern and type, ordered by question type as above and then by code in the order listed for `errorPattern`. An all-correct attempt has an empty array. |

Submit, submission replay, and Result derive diagnostics from the stored grades and the original version's keys. They identify observable answer outcomes. A blank question contributes to the denominator even when no answer row was saved.

Submitted question results expose `vocabulary` as an array of the admin-mapped shared words,
including each word's `id`, content, `isActive`, `isSaved` and personal `cardId` when saved.
Save selected words with `POST /api/vocabulary/cards` and
`{ "vocabularyId": "…", "sourceQuestionId": "…" }`. Source access requires the caller's
submitted result and an actual question/word mapping. A question may have zero or many
words, independently of evidenceSentence. Repeated saves preserve review progress.
`paraphrasePairs` remains available for explanations and Trainer; its IDs are no longer
Add Card inputs. See [Vocabulary integration](vocabulary-frontend-integration.md).

### Frontend responsibilities

- Render the timer from the server timestamps. Keep unsent changes through transient errors, confirm the number of unanswered questions, and lock inputs during Submit. Display the three TFNG options and the Sentence Completion word count or warning required by the UI.
- Render Review from Result and match each non-null `evidenceSentence` against `passageBody`. If a match is missing or ambiguous, show the supplied sentence separately. For a TFNG key of `Not Given`, show `explanation` and `unspecifiedPart` without a highlight, regardless of the learner's answer.
- When `relatedLessonId` is present, open that lesson and keep the attempt and question IDs in navigation state. Use `recommendation` for the action label and reason. A lesson link on its own is contextual navigation.
- Open [My Mistakes practice](my-mistakes-frontend-integration.md) with the attempt and question IDs from an incorrect or unanswered row. Practice leaves the exam result unchanged.
- From Reading Review, start [Trainer](paraphrase-trainer-frontend-integration.md) with
  `mode: "ReadingMistakes"` and the result's `attemptId`. On lesson detail, show **Practice**
  when `hasPracticeExercises` is true and start Trainer with `mode: "LessonPractice"` and
  the lesson's ID as `lessonId`. The displayed lesson examples are static. Marking a lesson
  complete is independent of practice.

### Example result

This synthetic fixture illustrates a correct answer, an incorrect Not Given item, and an unanswered item.

```json
{
  "attemptId": "01800000-0000-7000-8000-000000000001",
  "passageId": "01800000-0000-7000-8000-000000000002",
  "passageTitle": "Fixture passage",
  "rawScore": 1,
  "totalQuestions": 3,
  "approxBand": 4.5,
  "submittedAt": "2026-01-05T10:07:00+00:00",
  "timeSpentSeconds": 420,
  "durationSeconds": 1200,
  "questions": [
    {
      "questionId": "01800000-0000-7000-8000-000000000003",
      "type": "TrueFalseNotGiven",
      "prompt": "Birds build nests in spring.",
      "sortOrder": 1,
      "selectedAnswer": "True",
      "isCorrect": true,
      "correctAnswer": "True",
      "explanation": "The passage states this directly.",
      "evidenceSentence": "Birds build nests in spring.",
      "unspecifiedPart": null,
      "relatedLessonId": null,
      "paraphrasePairs": [],
      "errorPattern": null,
      "misleadingSentence": null
    },
    {
      "questionId": "01800000-0000-7000-8000-000000000004",
      "type": "TrueFalseNotGiven",
      "prompt": "The birds migrate in autumn.",
      "sortOrder": 2,
      "selectedAnswer": "False",
      "isCorrect": false,
      "correctAnswer": "Not Given",
      "explanation": "The passage describes nesting and does not state when the birds migrate.",
      "evidenceSentence": null,
      "unspecifiedPart": "The season in which the birds migrate.",
      "relatedLessonId": "01800000-0000-7000-8000-000000000006",
      "paraphrasePairs": [],
      "errorPattern": "NotGivenAsFalse",
      "misleadingSentence": "Birds build nests in spring.",
      "recommendation": {
        "lessonId": "01800000-0000-7000-8000-000000000006",
        "questionType": "TrueFalseNotGiven",
        "errorPattern": null,
        "action": "Learn",
        "reasonCode": "QuestionMapping",
        "isCompleted": false
      }
    },
    {
      "questionId": "01800000-0000-7000-8000-000000000005",
      "type": "SentenceCompletion",
      "prompt": "The nests are woven from ___.",
      "sortOrder": 3,
      "selectedAnswer": null,
      "isCorrect": false,
      "correctAnswer": "dry grass",
      "explanation": "The passage names the material.",
      "evidenceSentence": "The nests are woven from dry grass.",
      "unspecifiedPart": null,
      "relatedLessonId": null,
      "paraphrasePairs": [],
      "errorPattern": "Unanswered",
      "misleadingSentence": null
    }
  ],
  "passageBody": "Birds build nests in spring.\n\nThe nests are woven from dry grass.",
  "passageVersion": 1,
  "questionTypePerformance": [
    {
      "questionType": "TrueFalseNotGiven",
      "totalQuestions": 2,
      "correctCount": 1,
      "incorrectAnsweredCount": 1,
      "unansweredCount": 0,
      "accuracyPercent": 50
    },
    {
      "questionType": "SentenceCompletion",
      "totalQuestions": 1,
      "correctCount": 0,
      "incorrectAnsweredCount": 0,
      "unansweredCount": 1,
      "accuracyPercent": 0
    }
  ],
  "errorPatterns": [
    { "questionType": "TrueFalseNotGiven", "pattern": "NotGivenAsFalse", "count": 1 },
    { "questionType": "SentenceCompletion", "pattern": "Unanswered", "count": 1 }
  ]
}
```


## Content photos

Current learner catalogs include `photo` metadata or null. Use its learner URL with session
cookies to read the image; admin photo URLs remain restricted. See the [learner photo contract](learner-content-photos-api.md) for routes, eligibility and browser integration.
