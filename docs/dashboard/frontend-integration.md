# Learner dashboard v1 frontend handoff

The dashboard uses five authenticated reads and the existing Vocabulary due queue. All
six operations appear in Swagger under the same access-cookie scheme. Start with the
[API contract and JSON examples](contract.md).

## Load the page

After session restoration, start these requests independently through the existing
cookie-aware API client. Pass the same IANA `timeZone` on all of them. Use
`Intl.DateTimeFormat().resolvedOptions().timeZone` in the browser or omit the parameter for UTC.
Include the learner and timezone in client query keys. On logout or account change, clear the
previous learner's personalized dashboard and due queue from client state.

| Request | UI fields |
|---|---|
| `GET /api/dashboard/summary` | `learner.displayName`, `writingCredits.balance`, `completedReadingAttempts`, `completedLessons`, `suggestedLesson`, `experienceState`, `capabilities` and `nextActions`. |
| `GET /api/dashboard/reading-trend` | `latestEstimatedBand` and eight `points` ordered by `weekStart`. |
| `GET /api/dashboard/reading-accuracy` | `accuracyPercent` and `byQuestionType` for the supplied `period`. |
| `GET /api/dashboard/latest-reading` | Latest attempt, its score and up to three mistakes. |
| `GET /api/dashboard/latest-writing` | `latestSubmission` status and the independently selected `latestSuccessfulFeedback`. |
| `GET /api/vocabulary/reviews/due?page=1&pageSize=4` | `totalCount` for the count and `items` for the first four due cards. |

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
| `Unavailable` widget or false capability | Hide or explain the unavailable feature. Review history, paraphrase review and study time wait for later phases. The Writing acceptance flag controls new submissions. |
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

For Reading result questions, `selectedAnswer` can be null when unanswered. Use the available
`evidenceSentence` and `unspecifiedPart` fields. “Not Given” can have an unspecified part and no
evidence sentence. A `relatedLessonId` is optional and opens the lesson details. Use
`GET /api/writing/submissions/{id}` for Writing status and the `/detail` subresource if the user
opens their essay. Use the successful feedback's ID with
`GET /api/writing/submissions/{id}/result` for the full result.

Refresh the following reads after successful mutations.

- Reading start refreshes the summary. Submit refreshes the summary and all three Reading widgets.
- Lesson completion refreshes the lesson detail and summary.
- Card save or review completion refreshes the due queue and summary. Use the same timezone
  for the POST and subsequent GET.
- Writing acceptance or terminal settlement refreshes latest Writing and the credit balance.
  Refresh the summary if the dashboard is the balance source. Use the existing Writing status
  resource to poll a pending submission when needed.

## Suggested Lesson and the lesson page

Render the card from `suggestedLesson`. Use the title and open the lesson by `lessonId`.
For `ReadingMistakes`, use the question type to explain the suggestion, such as “Suggested
because of your mistakes on True / False / Not Given.” For `Starter`, present it as a place to
start. An explicit `null` means there is no lesson to suggest. `StartLesson` uses that same
lesson when it appears in the action list.

On the lesson page, load `GET /api/lessons/{lessonId}`. Show **Mark as complete** when
`isCompleted` is false and **Completed** when true. On click, send
`PUT /api/lessons/{lessonId}/completion` with body `{}`, content type `application/json`,
and `X-Requested-With: bandup` through the cookie-aware client. A successful response gives
the timestamp, including after a retry. Refresh the detail and summary to show the new
completion state, the lifetime count and the next suggestion. Clear the personalized lesson
detail along with the dashboard when the learner changes or signs out.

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
