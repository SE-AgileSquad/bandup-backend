# Learner dashboard v1 frontend integration

The Dashboard reads and Vocabulary due queue use the same access-cookie session. To test
against the backend branch that contains these endpoints, follow the
[local API and Swagger setup](../auth-local-setup.md#3-migrate-and-start-the-api). The
[API contract](contract.md) links to JSON fixtures for client development.

## Load the page

After session restoration, start these requests independently through the existing
cookie-aware API client. Pass the same IANA `timeZone` on all of them. Use
`Intl.DateTimeFormat().resolvedOptions().timeZone` in the browser or omit the parameter for UTC.
Include the learner and timezone in client query keys. On logout or account change, clear the
previous learner's personalized dashboard and due queue from client state.

| Request | UI fields |
|---|---|
| `GET /api/dashboard/summary` | `learner.displayName`, `writingCredits.balance`, `completedReadingAttempts`, `completedLessons`, `mistakesNeedingPracticeCount`, `suggestedLesson`, `experienceState`, `capabilities` and `nextActions`. |
| `GET /api/dashboard/reading-trend` | `readingTrend.data.latestEstimatedBand` and eight `points` ordered by `weekStart`. |
| `GET /api/dashboard/reading-accuracy` | `readingAccuracy.data.accuracyPercent` and `byQuestionType` for the supplied `period`. |
| `GET /api/dashboard/latest-reading` | `latestReading.data` contains the latest attempt, its score and up to three mistakes. |
| `GET /api/dashboard/latest-writing` | `latestWriting.data.latestSubmission` status and the independently selected `latestSuccessfulFeedback`. |
| `GET /api/dashboard/reviews` | `reviews.data.dueVocabularyCount`, `dueParaphraseCount`, `totalDueCount` and `previewItems` when `capabilities.reviewSummary` is true. |
| `GET /api/dashboard/study-time` | `studyTime.data.totalSeconds` and daily `days` for this week's study chart. |
| `GET /api/vocabulary/reviews/due?page=1&pageSize=4` | `totalCount` and `items` for the fallback due preview. The full practice screen uses the paginated queue. |

Use the real credit balance for the dashboard and sidebar. The current frontend credit helper
uses a mocked allowance or calls `/me/credits`. Use `writingCredits.balance` from the summary,
or share `creditBalance` from the existing `GET /api/auth/me` cache. The balance has no maximum
allowance field.

Use `context.today` and the response's period for calendar labels. Dates such as `weekStart`
and `dueDate` are ISO calendar dates in the selected zone. UTC timestamps such as `submittedAt`
are instants that can be formatted for the learner.

## Render loading, data and errors

| State | Behavior |
|---|---|
| Loading | Render a skeleton for that widget. Other requests can complete independently. |
| `NewLearner` summary | Show onboarding actions and real zero counts. |
| `Ready` widget | Render its data. A real 0% or zero balance is valid. |
| `Empty` widget | Show a prompt for the next learning action. The response has `data: null`. |
| `Unavailable` widget or false capability | Hide or explain the unavailable feature. The Writing acceptance flag controls new submissions. |
| Failed widget request | Keep the other cards visible. Show a Retry action for that request with its `traceId` when available. |
| HTTP 401 | Use the existing session-refresh flow. If the session cannot be restored, show sign-in and clear personalized data. |

Render a gap for a week with a null band. Use an empty state for a question type with null
accuracy. Label both Reading and Writing bands as estimated. `latestSuccessfulFeedback: null`
can accompany a valid Queued, Processing or Failed submission. Show pending status together
with older successful feedback when present.

If the trend request fails, refetch the trend alone with the same timezone. For a validation
error, correct the request parameter before retrying. The dashboard reads and due queue return
`Cache-Control: no-store`. Keep any client query-cache data scoped to the current session.

## Wire the action buttons

Read the action `kind` and its typed `resourceId` from the summary. Preserve the order in
`nextActions` and use the application's existing destinations.

| Kind | ID and destination |
|---|---|
| `StartLesson` | Lesson ID. Load `GET /api/lessons/{lessonId}` in the lesson view. |
| `StartReading` | Passage ID. Use the existing Reading test flow for that passage. |
| `ResumeReading` | Attempt ID. Read `GET /api/attempts/{attemptId}` for its passage ID, state and deadline, then open the existing test view. If it has finished while the dashboard was open, refresh the summary and offer the result if available. |
| `ReviewReadingResult` | Attempt ID. Read `GET /api/attempts/{attemptId}/result` for the passage ID and complete review. The latest Reading widget already includes both IDs for its own link. |
| `ReviewVocabulary` | Open the existing due queue. This action has no `resourceId`. |
| `ReviewParaphrases` | Start the [Trainer](../paraphrase-trainer-frontend-integration.md) in `DueReviews` mode. This action has no `resourceId`. |
| `PracticeMistakes` | Open My Mistakes at `GET /api/me/mistakes`. This action has no `resourceId`. |

For Reading result questions, `selectedAnswer` can be null when unanswered. Use the available
`evidenceSentence` and `unspecifiedPart` fields. “Not Given” can have an unspecified part and no
evidence sentence. A `relatedLessonId` is optional and opens the lesson details. Use
`GET /api/writing/submissions/{id}` for Writing status and the `/detail` subresource if the user
opens their essay. Use the successful feedback's ID with
`GET /api/writing/submissions/{id}/result` for the full result.

Refresh the following reads after successful mutations.

- Reading start refreshes the summary. Submit refreshes the summary and all three Reading widgets.
- Lesson completion refreshes the lesson detail, summary and any open Reading result or latest
  Reading preview so the recommendation reflects the new completion state.
- Card save or deletion refreshes saved cards, the due queue, the reviews widget and summary.
  Also invalidate the catalog search results, any open Reading result and latest Reading:
  their isSaved/cardId values change even though the question content and score do not.
  Vocabulary review completion refreshes the due queue, widget and summary. Use the same
  timezone for Vocabulary scheduling and Dashboard requests.
- Paraphrase review completion refreshes the reviews widget and summary. A My Mistakes retry
  refreshes practice status and the summary.
- Writing acceptance or terminal settlement refreshes latest Writing and the credit balance.
  Refresh the summary if the dashboard is the balance source. Use the existing Writing status
  resource to poll a pending submission when needed.

## Suggested Lesson and the lesson page

Render the card from `suggestedLesson` and open the lesson by `lessonId`. Use the nested
`recommendation.action` to label it Learn or Review and use `reasonCode` for context. A
mistake-based suggestion uses the latest result as a prompt for what to practice next.
An explicit `null` means there is no lesson to suggest. The existing `StartLesson` action
uses the same lesson ID and recommendation when it appears in the action list.

On the lesson page, load `GET /api/lessons/{lessonId}`. Show **Mark as complete** when
`isCompleted` is false and **Completed** when true. On click, send
`PUT /api/lessons/{lessonId}/completion` with body `{}`, content type `application/json`,
and `X-Requested-With: bandup` through the cookie-aware client. A successful response gives
the timestamp, including after a retry. Refresh the list, detail and summary to show the new
completion state, the lifetime count and the next suggestion. Clear the personalized lesson
detail along with the dashboard when the learner changes or signs out.

## Due reviews and mistakes

Use the reviews widget when `capabilities.reviewSummary` is true. In `Ready`, use
`dueVocabularyCount` and `dueParaphraseCount` for the separate queues and `totalDueCount`
for their sum. `dueCount` remains the vocabulary count for existing clients.
Vocabulary uses the selected learner timezone. Paraphrases use the server UTC date and
the same content eligibility as Trainer. Both counts include overdue reviews.

`previewItems` still contains up to four vocabulary reviews ordered by due date and review ID.
Display `paraphrase` when present, and use `reviewId` to complete a vocabulary review.
Open Trainer in `DueReviews` mode for paraphrases. A paraphrase-only queue or history-only
week is `Ready` with an empty vocabulary preview. `Empty` means both queues and weekly
history are empty and `data` is null. Retry a widget HTTP error independently.
See the [ready](examples/reviews-ready.json), [history-only](examples/reviews-ready-history-only.json),
[empty](examples/reviews-empty.json) and [unavailable](examples/reviews-unavailable.json) examples.

Gate the weekly total on `capabilities.reviewHistory`, which is true with the live projection.
Label it as SRS reviews this week. Both Vocabulary outcomes and Trainer answers that apply
SRS count. The total excludes replays and unrecorded legacy activity. Deleting a vocabulary
card preserves its recorded completions. With `Unavailable` / `TRACKING_NOT_IMPLEMENTED`,
use the paginated Vocabulary queue for due cards and hide the weekly total.

`mistakesNeedingPracticeCount` counts both `NotPracticed` and `NeedsPractice` occurrences.
Corrected occurrences stay in My Mistakes history.

For joint acceptance, save the same approved pair twice and confirm both responses identify
one card and review. For a due card, complete its review, then retry with the original
`Idempotency-Key` and identical outcome/timezone. Refresh the queue and reviews widget.
Verify that dueCount dropped by one and reviewedThisWeek increased by one; the retry must
not change either count or the schedule. Both correct and incorrect completions count.
The header remains optional for existing callers; without it, a request is a new completion
and must pass the normal due check. Use a fresh key for a genuine later review.

Reading result questions now expose `vocabulary`: the shared admin-mapped word cards,
including content, isActive, isSaved and the caller's cardId. Show Add on active, unsaved
items even when evidenceSentence is absent. Send `POST /api/vocabulary/cards` with
`{"vocabularyId":"…","sourceQuestionId":"…"}`. The backend checks the mapping and
submitted-result ownership. Paraphrase pair IDs are no longer Add Card inputs.
See the [Vocabulary integration contract](../vocabulary-frontend-integration.md).

## Active study time

Start tracking in an active Reading, Lesson, or Vocabulary practice screen. Create a fresh
session UUID and send `POST /api/dashboard/study-activity` roughly every 15 seconds while
the screen is visible, focused, and recently used. Stop after 60 seconds without interaction,
on blur, or when leaving the screen. Start a new session when practice resumes.

Send `Content-Type: application/json` and `X-Requested-With: bandup` through the cookie-aware client.

```json
{"sessionId":"018fa525-5529-7770-8df2-b455acbf0ce5","sequence":1,"area":"Reading"}
```

Use `Reading`, `Lesson`, or `Vocabulary` for `area`. Increment `sequence` for each heartbeat
and reuse the same value if that request is retried. Expect `204`. The first heartbeat
establishes a starting point. The next timely heartbeat records the elapsed interval.

Read `GET /api/dashboard/study-time` with the learner's timezone and refetch after returning
from practice. Render the chart from `studyTime.data.days` and its total from
`studyTime.data.totalSeconds` when `Ready`. Use an empty state when `Empty`. Apply the API
migration before testing. Both endpoints work for integration testing while the summary
capability is false. Once the frontend sends activity and the chart has been verified,
set `Features__StudyTimeTrackingEnabled=true` in the API deployment to advertise the
capability. See the [weekly chart fixture](examples/study-time.json).

## First-release acceptance

Use [Swagger and local auth setup](../auth-local-setup.md), then exercise these scenarios.

1. Sign in as a fresh learner. Load the summary, the four widgets and due queue. Verify the real
   credit balance, applicable onboarding actions, explicit Empty widgets and zero due cards.
2. Start a published passage and check the resume action. Submit a result with an incorrect
   answer and an unanswered question. Check that the summary count increases, the trend
   has an estimated band and gaps, accuracy includes the unanswered question, and the
   mistake preview agrees with the full result.
3. Use a learner with due vocabulary and saved Writing feedback. Compare the summary action
   and due-list total using the same zone. Check that a newer pending Writing submission can
   coexist with the older scores.
4. Simulate a single trend failure in frontend development. Keep the summary and other widgets
   visible, then retry only the chart. The automated HTTP scenario covers a 500 followed by a
   successful chart retry with the same session and parameters.
5. In a separate session, verify that the other learner sees only their own activity. Verify
   that a 401 goes through session handling and that an invalid timezone returns a 400.

The verification uses PostgreSQL test fixtures for the backend and published JSON examples
for the response shapes. Frontend visual verification is part of integrating the screens.
