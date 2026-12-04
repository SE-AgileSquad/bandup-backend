# Learner dashboard contract v1

## Delivery status and scope

Phase 1 defines Application DTOs, executable calendar/accuracy rules and checked JSON examples.
Phase 2 implements GET /api/dashboard/summary with its handler, module-owned database reads,
OpenAPI operation and HTTP/PostgreSQL tests. Phase 3 implements Reading trend, accuracy and
latest-result previews using the same authentication, calendar and deadline orchestration.
Phase 4 implements the latest Writing widget and learner-local Vocabulary review dates.
Phase 5 verifies the published examples against HTTP responses, documents the authenticated
reads in OpenAPI and provides the [frontend handoff](frontend-integration.md).
Phase 6 records lesson completion and adds a Suggested Lesson to the summary.
Phase 7 adds the dashboard reviews endpoint and its Application read contract.
Phase 8 adds active study tracking and weekly study-time totals.
Reading & Learning Loop Phase 4C connects the live review queues and mistake practice counts.
Example IDs, names, credit balances and scores are synthetic, not seed data or runtime defaults.

Decisions: deliver existing-data widgets first; overall accuracy means Reading only; use the
learner's IANA timezone with UTC fallback, except for paraphrase scheduling, which uses UTC.

Existing sources are authenticated Identity, Billing credit accounts, submitted Reading
attempts, published Lessons, Vocabulary review state and persisted Writing submissions/results.
There is no new Dashboard entity/table. The Admin dashboard remains separate.

## HTTP boundary and widget delivery

Dashboard widget routes are owner-only authenticated GETs using the existing cookie session. Never accept
a target user ID. Return `Cache-Control: no-store`; errors use the existing ProblemDetails
format with `code`, `traceId` and the response `X-Request-Id`. Authentication failure is a 401,
not an empty dashboard. Invalid parameters are 400 VALIDATION_ERROR. Unexpected failures are
500 INTERNAL_ERROR, not fabricated zeros. GETs have no body.

| Route | Application response | Implementation status |
|---|---|---|
| GET /api/dashboard/summary | DashboardSummaryDto | Implemented in phase 2 |
| GET /api/dashboard/reading-trend | DashboardReadingTrendResponse | Implemented in phase 3 |
| GET /api/dashboard/reading-accuracy | DashboardReadingAccuracyResponse | Implemented in phase 3 |
| GET /api/dashboard/latest-reading | DashboardLatestReadingResponse | Implemented in phase 3 |
| GET /api/dashboard/latest-writing | DashboardLatestWritingResponse | Implemented in phase 4 |
| GET /api/dashboard/reviews | DashboardReviewsResponse | Live vocabulary and paraphrase due counts. |
| GET /api/dashboard/study-time | DashboardStudyTimeResponse | Implemented in phase 8 |

Each accepts optional `timeZone`, for example `?timeZone=Asia%2FTehran`. The browser obtains its
IANA ID from `Intl.DateTimeFormat().resolvedOptions().timeZone`. Supply the same zone to all
dashboard requests. MVP periods are fixed: 30 accuracy days and eight trend weeks; there are
no `days`, `weeks`, arbitrary date-range or user-ID inputs in v1.
All Dashboard routes reject duplicate timeZone values and unknown query parameters, including userId.
Authorization and parameter validation run before any deadline finalization. No-store also covers
400, 401 and 500 responses. Dashboard GETs require neither a JSON body nor a CSRF header.

Use GET /api/vocabulary/reviews/due for the paginated practice queue and for the due count
and preview while the reviews widget is unavailable. Pass the same timeZone to all requests.
Existing Reading result and Writing status/result routes remain the full-detail destinations.

## Common context and calendar

Every response carries `context.generatedAt` (server UTC instant), `context.timeZone` (resolved
zone) and `context.today` (date in that zone). Each request captures one instant through
TimeProvider and creates one DashboardCalendar; it must not repeatedly read the clock while
calculating sections. Separate HTTP requests can have different generatedAt values.

Omitting timeZone means UTC. Empty, whitespace, unknown, Windows-style IDs and IDs longer than
100 characters fail validation on `timeZone`; do not silently replace invalid input with UTC.
The host must provide normal .NET timezone/ICU data. No frontend-supplied offset or current
timestamp replaces the server clock. Times stay stored in UTC; calendar dates use YYYY-MM-DD.

Periods use local startDate inclusive and endDateExclusive. Convert each date boundary with
the selected zone; never assume a local day is 24 hours. An ambiguous midnight selects its
earliest instant (larger UTC offset); a skipped midnight advances to its first valid minute.
Calculations use the host's timezone rules; v1 does not repair differences in historical
timezone databases between operating systems.

Accuracy covers today plus the previous 29 local dates. Trend covers the current Monday–Sunday
week plus seven preceding weeks. The current week/day is partial. Limit qualifying event
timestamps to `<= generatedAt` as well as `>= start` and `< end`; future records do not qualify.
At 2026-12-01 in Asia/Tehran, accuracy is [2026-11-02, 2026-12-02) and trend is
[2026-10-12, 2026-12-07). UtcBounds provides real instant boundaries for these dates.

## Summary and onboarding

Read the current credit account balance; do not hardcode the signup grant, a maximum allowance,
a subscription tier or a Free badge. Zero is a valid balance. A missing required credit account
is an integrity failure, not a balance of zero. DashboardCreditsDto deliberately has no `total`.

completedReadingAttempts is a lifetime count of Submitted attempts at the cutoff. Count retakes
individually; do not relabel this as unique passages. Exclude InProgress and Expired attempts.
Deadline-finalized submissions count exactly like manually submitted attempts.

NewLearner means no started Reading attempt, saved VocabCard, due paraphrase review, Writing
submission or recorded lesson progress exists at the cutoff. Otherwise use Active, even if the learner has no scored
reading result yet. Login, signup credits and opening the dashboard do not establish learning
activity. Lack of lesson telemetry is not evidence that a lesson was completed.

Return at most three nextActions, without duplicates, in this priority: an eligible active
Reading attempt, due paraphrases, due vocabulary, latest Reading result with mistakes,
mistakes needing practice, the suggested lesson, then a published Reading passage.
`ReviewParaphrases`, `ReviewVocabulary` and `PracticeMistakes` have no `resourceId`.
StartLesson/StartReading/ResumeReading/ReviewReadingResult require an ID. Frontend maps the action kind to its own
route; titles are content titles or safe display copy, not executable URLs. Omit a recommendation
when its content is unavailable. Active attempts must still be within their usable deadline.
The resume choice is newest by startedAt then attempt ID descending, with a published passage
and expiresAt strictly after generatedAt. The client needs the published passage to render
the test, and submission grace is outside the available study time. ReviewReadingResult
refers to the latest submitted result only when that result has mistakes; an older failure is
not resurfaced after a newer perfect result. The existing attempt and result routes remain
available for archived passages. StartReading also selects published content.

The vocabulary action, due list and reviews widget use the same owner, date and due-item
selection rules. The summary offers a ReviewVocabulary action when at least one card is due
and the action fits the existing priority.

The summary adds `mistakesNeedingPracticeCount` for the learner's historical mistake
occurrences whose latest retry is incorrect or absent. Occurrences with a correct latest
retry remain available in My Mistakes history.

Capabilities describe actual implemented workflows. `lessonProgressTracking` is true.
`reviewSummary` and `paraphraseReviews` are true with the live review projection.
`reviewHistory` is false while exact review event history is unavailable.
Phase 8 exposes the study APIs. `studyTimeTracking` follows
`Features:StudyTimeTrackingEnabled`, which defaults to false until frontend integration is verified.
Both study APIs are available for integration testing regardless of this summary flag.
writingSubmissionEnabled reflects Features:WritingSubmissionEnabled only: it is not proof the
evaluation consumer is operational, and does not disable reading historical feedback.

See [new learner](examples/summary-new.json) and [active learner](examples/summary-active.json).

## Lesson completion and Suggested Lesson

| Route | Request | Success |
|---|---|---|
| `GET /api/lessons` | Signed-in learner; optional `questionType`, `page`, and `pageSize`. | Paginated published lessons with `isCompleted` and nullable `completedAt` for each item. |
| `GET /api/lessons/{lessonId}` | Signed-in learner, lesson ID in the path. | The published lesson with `isCompleted` and nullable `completedAt` for that learner. |
| `PUT /api/lessons/{lessonId}/completion` | Signed-in learner, lesson ID in the path, `X-Requested-With: bandup` and `{}` as `application/json`. | `200` with `lessonId` and the original `completedAt`, including on a repeat call. |

These routes return `Cache-Control: no-store`. Individual requests for missing, draft and archived lessons return
`404`. A GET of an incomplete lesson returns `isCompleted: false` and `completedAt: null`.
Completion is an explicit action. The server records one UTC timestamp per learner and lesson.
The [lesson detail](examples/lesson-incomplete.json) and [completion receipt](examples/lesson-completion.json)
examples show the response shapes.

`completedLessons` counts lifetime completions with `completedAt <= context.generatedAt`,
including lessons later archived by an admin. If the same lesson becomes published again, its
completion still applies. The current admin lifecycle treats archival as terminal.

`suggestedLesson` contains `lessonId`, `title`, and `reason` (`ReadingMistakes` or `Starter`).
A `ReadingMistakes` suggestion also includes `questionType`. Selection considers the latest
graded Reading attempt as of `generatedAt`, including deadline-finalized results. For each
represented type with misses, priority is `(incorrect answered + unanswered) / (total + 2)`
before rounding. Ties use question-type order (`TrueFalseNotGiven`, then `SentenceCompletion`).
Within each type, try exact mappings in descending observed frequency with ties in diagnostic
enum order, then the type default. Unanswered questions contribute to priority and can use
the type default. Skip unavailable and ineligible candidates and try each lesson at most once
per type. This is a next-action heuristic based on one attempt.

The optional nested `recommendation` has `lessonId`, `questionType`, nullable `errorPattern`,
`action`, `reasonCode`, and `isCompleted`. An incomplete published lesson is `Learn` with
`ExactPattern` or `QuestionTypeFallback`. A completed published lesson is `Review` with
`MistakeAfterCompletion` only if the relevant submission is strictly later than `completedAt`.
The nested pattern identifies the exact mapping and is null for fallback mappings. If all
mistake-based candidates are ineligible, the first incomplete published lesson by sort order,
title and ID is `Learn` with `StarterFallback`. Return `suggestedLesson: null` if no eligible
lesson exists. When the legacy `StartLesson` action fits, it uses the same ID and recommendation
metadata, including when its nested action is `Review`.

## Widget states and independent failure

Use the repository's camelCase property names and string enum values (Ready, Empty, Unavailable).
Ready requires data and no reasonCode. Empty means the supported query succeeded with no
relevant data: data is explicitly null and reasonCode absent. Unavailable has null data and a
stable nonempty reasonCode, for example TRACKING_NOT_IMPLEMENTED, for a deliberately unsupported
workflow. It must not be used to catch a database exception or a timeout.

A failed widget request uses HTTP ProblemDetails. The frontend keeps successful widgets and
offers retry for that request. It must not interpret a 401 as a local widget error. A common
database outage can affect multiple requests; the contract does not promise they remain healthy.
No combined “partial dashboard” HTTP response or generic widget execution framework is needed.
The first release represents deferred features through capabilities, not fake widget values.

For example, [summary-active.json](examples/summary-active.json) can succeed while the separate
trend request returns [reading-trend-error.json](examples/reading-trend-error.json). This is a
contract example, not a frontend implementation or proof that an endpoint has been exercised.

## Vocabulary review widget

`GET /api/dashboard/reviews?timeZone=Asia%2FTehran` uses the signed-in learner and the common
dashboard timezone rules. It returns `context`, the current local Monday–Sunday `period`
(next Monday is `endDateExclusive`), and the `reviews` widget.

| State | Response |
|---|---|
| `Ready` | `data` contains the separate and total due counts, `dueCount`, `reviewedThisWeek` and `previewItems`. |
| `Empty` | All due counts are zero, no weekly completions are reported and `data` is `null`. |
| `Unavailable` | The Vocabulary projection is absent. `data` is `null` and `reasonCode` is `TRACKING_NOT_IMPLEMENTED`. |

`dueVocabularyCount` uses the selected learner timezone and is also returned under the
legacy `dueCount` field. `dueParaphraseCount` uses the UTC date of `context.generatedAt`
and the Trainer's eligibility rules, including published links and complete, approved,
nonwithdrawn content. Both include overdue reviews. `totalDueCount` is their sum.
Each vocabulary preview item has `reviewId`, `word`, nullable `paraphrase` and `dueDate`.
Use `reviewedThisWeek` only with `capabilities.reviewHistory`. The current schema stores the
latest completion per review and cannot reconstruct all events or repeat reviews in a week.
The production projection keeps the integer field at zero for compatibility.

Dashboard calls `IVocabularyDashboardQueries.GetReviewsAsync` with the learner ID, local date,
UTC week start, UTC cutoff, and a preview limit of four. Vocabulary owns the production
implementation and service registration. Both due counts and the vocabulary preview come
from one snapshot. The preview is ordered by due date then review ID. The summary uses the
same eligibility queries to decide whether to offer each action.

See the [ready](examples/reviews-ready.json), [empty](examples/reviews-empty.json), and
[unavailable](examples/reviews-unavailable.json) response examples.

## Active study time

`POST /api/dashboard/study-activity` accepts a JSON heartbeat from the signed-in learner.
Use `Content-Type: application/json` and `X-Requested-With: bandup`.

```json
{"sessionId":"018fa525-5529-7770-8df2-b455acbf0ce5","sequence":1,"area":"Reading"}
```

Use a new UUID for each continuous foreground session and increment the sequence on each
heartbeat. The supported areas are `Reading`, `Lesson`, and `Vocabulary`. The server returns
`204` for accepted signals and replays. The first heartbeat establishes a starting point.
Consecutive signals in the same session credit the elapsed server time when they arrive
5–25 seconds apart. A sequence gap or longer delay establishes a new starting point.
Reusing a session ID with a different area returns `409`.

`GET /api/dashboard/study-time?timeZone=Asia%2FTehran` returns the current local Monday–Sunday
week and a `studyTime` widget. When `Ready`, it returns `totalSeconds` and seven ordered
`days` with `date` and `seconds`. Overlapping intervals are merged across tabs and areas.
Split intervals at learner-local midnight and sum whole daily seconds for the weekly total.
With zero seconds, return `Empty` and `data: null`. Counts begin when tracking is enabled.
Both routes return `Cache-Control: no-store`. [Study-time example](examples/study-time.json)

In Swagger, sign in and send a heartbeat with sequence 1. Send sequence 2 with the same
session and area roughly 15 seconds later. Read the study-time widget, replay sequence 2,
and verify the total stays the same.

## Reading metrics and review

Use Submitted attempts with recorded grades. Reuse existing CloseDueAttempts command orchestration
before Reading-dependent dashboard reads so a saved overdue attempt is finalized consistently
with existing history endpoints. Do not hide writes in a query service. Preserve existing locks,
transactions and deadline rules; this feature does not introduce another grading engine.

Overall accuracy is `100 * sum(rawScore) / sum(totalQuestions)` across all qualifying attempts in
the 30-day period. Round once to one decimal place, midpoint away from zero. A zero denominator
means no accuracy value, not 0%. For example, 8/10 plus 1/2 is 9/12 = 75%, not 65%. A valid 0/10
is 0%. Sum counts before rounding or grouping; use wide counts to avoid integer overflow.

Per-type accuracy uses all question slots of submitted attempts, LEFT JOINing saved answers;
an unanswered question still belongs in the denominator. Current supported types are
TrueFalseNotGiven and SentenceCompletion, returned in that order. Include both rows; a type with
no questions has correctAnswers=0, totalQuestions=0, accuracyPercent=null. An overall empty
period returns an Empty widget. Vocabulary/paraphrase outcomes never enter Reading accuracy.

The trend's latestEstimatedBand is the latest stored non-null estimated band over the learner's
entire submitted history, with its attempt ID and date; it can predate the eight-week period.
Within each week choose the last submitted attempt having a stored band, not the highest score
or an average. Break equal timestamps by attempt ID descending. Return exactly eight ascending
Monday points when Ready. Missing weeks contain explicit null estimatedBand and attemptId; do
not fill with zero or carry the previous value. If no estimated result exists, return Empty;
the client can build an empty chart grid from period. Labels must say “Estimated Reading band.”
Do not recompute historical bands. Comparative delta badges are deferred in v1.

Phase 3 reads the current band and all weekly points in one PostgreSQL statement, returning
eight bounded rows through the Exams Application interface. Accuracy's stored totals and
per-type question counts also share one statement snapshot. Concurrent deadline finalization
therefore cannot mix two different snapshots within those responses. Requests remain
independent; there is no shared transaction across the dashboard's HTTP requests. All SQL
values are bound parameters. Missing stored grades or disagreement between aggregate and
question totals is an integrity error, not an Empty result or a fabricated percentage.

Latest Reading is the latest Submitted attempt by submittedAt then ID descending, independent
of the chart/accuracy period. Reuse existing owner/status guards and QuestionResultDto review
semantics; do not reveal answer keys from in-progress or non-owned attempts. Include at most
three wrong/unanswered questions, ordered by sortOrder then question ID, and link to the full
existing result. All-correct attempts are Ready with an empty mistakes array. Optional evidence
and lesson mappings remain optional. NotGiven can use unspecifiedPart without evidenceSentence.
Scores are persisted. Review content uses the attempt's original passage version and live
lookups for approved paraphrases and completion-aware lesson recommendations.

See [accuracy](examples/reading-accuracy.json), [trend](examples/reading-trend.json),
[empty trend](examples/reading-trend-empty.json) and [Reading preview](examples/latest-reading.json).

## Writing preview

Reuse the current submission/feedback storage and WritingEvaluationStatus enum: Queued,
Processing, Succeeded, Failed. Read historical titles from the immutable submission-time prompt
snapshot. latestSubmission is newest by submittedAt then ID descending. latestSuccessfulFeedback
is independently the newest Succeeded submission by submittedAt then ID descending, with stored
feedback; it need not be the latestSubmission. All selections are owner-scoped and cutoff-bound.
Include only results terminal by generatedAt. If the latest submission transitioned later,
show Processing when it had started by that instant and Queued otherwise. A Succeeded row
without complete feedback is an integrity failure. Use persisted overall and criterion scores
with “estimated”. Pending submissions omit completedAt.

No submissions means Empty. A first Queued/Processing/Failed submission means Ready with its
status and latestSuccessfulFeedback=null. A new pending/failed submission must not hide an older
successful score. The DTO intentionally excludes essay text, prompt text, feedback summary,
explanations and evidence excerpts; full details remain on existing owner-only Writing routes.
Never display invented scores to fill the card. Do not duplicate submission, settlement, refund
or polling logic in Dashboard.

Features:WritingSubmissionEnabled gates new acceptance, not historical reads. The current
Worker registers publication and expiration services; the real evaluator/consumer remains
separate work documented in [Writing operations](../writing/operations.md). Keep acceptance
disabled until that integration is ready. Turning it off does not erase existing submissions.

The latest-writing endpoint shares the Writing privacy metadata for exceptions, logs and Sentry.
The telemetry path filter also recognizes this route after the private scope ends. The read
selects both submissions and the numeric scores together in one PostgreSQL statement.
It performs no Reading attempt finalization or Writing settlement.

See [older success with new pending submission](examples/latest-writing.json),
[first submission pending](examples/latest-writing-pending.json) and [no submissions](examples/latest-writing-empty.json).

## Implementation and review boundaries

API remains thin; Application owns requests, DTOs and metric/calendar rules. Infrastructure
implements bounded owner-scoped read projections behind Application interfaces in later
phases. Reuse module Application contracts; keep source-module projection responsibility with
its owning query adapter. Do not use HTTP calls to this API or page through all history to
calculate totals. Do not run concurrent operations on one scoped DbContext. Evaluate existing
indexes before adding migrations. Start without a Dashboard table or Redis result cache.

Phase 2 implements summary queries/handler/endpoint, deadline finalization and server-clock integration. Phase 3
adds Reading aggregates using the same finalization orchestration. Phase 4 aligns Vocabulary calendar
behavior and adds the Writing preview and its privacy protection. Phase 5 verifies HTTP auth, ownership,
OpenAPI, no-store, boundaries, independent retry and the frontend handoff. The examples serve
as HTTP response-shape fixtures. Scenario tests check results against the seeded learners and
activity, so dynamic IDs, timestamps and metric values can vary from the examples.

Phase 6 uses the existing LessonProgress table and uniqueness rule. It adds no migration or
configuration key. Phase 7 adds durable review events, retry-safe completion and optional
paraphrases on vocabulary cards. Phase 8 adds bounded active study-time tracking.

## Try the implemented summary in Swagger

Run the API normally with the existing secrets/dependencies and an up-to-date database.
Phase 2 adds no configuration key or migration. Sign in through an existing authentication
endpoint so the same browser has its access cookie, then execute GET /api/dashboard/summary.
Leave timeZone unset for UTC, or enter Asia/Tehran (not a numeric offset). There is no request body.
The response contains the real balance, lifetime submitted count, onboarding state, capability
flags and at most three available actions; fixtures are not injected into the response.

A fresh learner has zero completed attempts and NewLearner state. Start an existing published
Reading passage through POST /api/attempts, then read the summary again: it becomes Active and
offers ResumeReading while usable time remains. Submit an attempt and read again: the count
increases and an imperfect latest result can offer ReviewReadingResult. Saving vocabulary or
submitting Writing also establishes activity. Opening a lesson does not establish completion.

For source review, start with DashboardEndpoints, GetDashboardSummaryQuery and its handler.
The handler composes Identity/Billing/Exams/Learning/Reading/Vocabulary/Writing Application
interfaces sequentially. Summary reads use bounded projections in the owning adapters.
The summary and Reading widgets can finalize overdue attempts through the existing Exams command.

## Try lesson completion in Swagger

1. Sign in, then use `GET /api/dashboard/summary` to find a suggested lesson. If there is no
   suggestion, use a learner with an unfinished published lesson.
2. Execute `GET /api/lessons/{lessonId}` with that ID. Verify `isCompleted: false` and `completedAt: null`.
3. Execute `PUT /api/lessons/{lessonId}/completion` with body `{}` and `X-Requested-With: bandup`.
   Repeat it and check that both responses show the same `completedAt`.
4. Reload the lesson detail and summary. The lesson now shows as completed, the count increases
   once, and the dashboard advances to the next eligible lesson or returns `suggestedLesson: null`.

## Try the implemented Reading widgets in Swagger

Phase 3 adds no migration, configuration, secret or Worker requirement. Use the same signed-in
browser session as the summary. All three are GET requests with no body and optional timeZone:

| Endpoint | What to inspect |
|---|---|
| /api/dashboard/reading-trend | Latest stored estimated band and eight ordered weekly points |
| /api/dashboard/reading-accuracy | Thirty-day question totals, percentage and both question types |
| /api/dashboard/latest-reading | Latest submitted attempt and up to three ordered mistakes |

For example, enter Asia/Tehran in Swagger's timeZone field; omission uses UTC. Repeated, empty,
unknown and Windows-style values are invalid, as are unsupported query parameters. Periods
remain fixed by the v1 contract; do not send weeks, days, userId or attemptId.

A learner with no submitted results gets 200 and an Empty widget with data=null. Starting an
attempt does not expose an answer key. Complete an attempt through the existing Exams endpoints
and call these widgets again. Compare latest-reading with GET /api/attempts/{attemptId}/result:
its mistakes reuse the same correct answers, evidence/unspecified part, published lesson mapping
and approved paraphrase pairs. The canonical TFNG answer string is "Not Given". Archived
passages retain their historical results. A perfect result has an empty mistakes array.

An all-wrong submitted result has Ready accuracy of 0%, while no questions in the period gives
Empty. An unpractised question type has null accuracy. A latest result older than eight weeks
can still supply the current band while every chart point is null; never fill those gaps with
zeros. Latest-reading is lifetime-based, independent of the thirty-day accuracy window.

All three routes reuse deadline finalization before reading, so saved overdue answers are
graded once and included; another learner's attempts are untouched. Failed requests use normal
ProblemDetails. The latest preview also documents 404/409 from the existing result guards if
the selected result becomes unavailable; these are not Empty responses. A failed trend request
does not prevent the separately requested summary or accuracy response from succeeding.

Review DashboardEndpoints, ReadDashboardReading and IExamDashboardQueries in that order. The
Application handlers own calendar windows, metric rounding and preview selection. The Exams
adapter selects submitted owner-scoped data and performs the aggregates; the existing result
handler retains authority over revealing question review. No new domain entity, grading rule,
answer storage, study-time tracking or cache is introduced by this phase.

## Try the Vocabulary and Writing widgets in Swagger

Sign in and use the same IANA timeZone on Vocabulary requests and the dashboard summary.
Phase 4 uses the existing configuration and schema.

| Method and route | Input and result |
|---|---|
| POST /api/vocabulary/cards | Optional query timeZone. JSON body such as `{"word":"nest","contextSentence":"Birds build nests."}`. Saves a card and returns its reviewId and dueDate. |
| GET /api/vocabulary/reviews/due | Optional timeZone, page and pageSize. Use page=1 and pageSize=4 for a four-item preview. totalCount counts all due cards, including overdue ones. |
| POST /api/vocabulary/reviews/{reviewId}/complete | Optional query timeZone. JSON body `{"isCorrect":true}`. An early review returns 409. |
| GET /api/dashboard/summary | Optional timeZone. Check nextActions for ReviewVocabulary when a card is due and the action fits the existing priority. |
| GET /api/dashboard/reviews | Optional timeZone. Compare vocabulary with its local due queue and paraphrases with the UTC Trainer queue. |
| GET /api/dashboard/latest-writing | Optional timeZone. No body. Check latestSubmission and latestSuccessfulFeedback independently. |

Omitting timeZone uses UTC. Blank, repeated or invalid values return 400 VALIDATION_ERROR.
Saving starts review on the next local date. Completing a review calculates the next due date
from the local completion date and stores lastReviewedAt in UTC. Existing dueDate values stay
as stored calendar dates and are compared to today in the requested zone. Around midnight a
legacy card can become available earlier or later than under UTC. Keep the client's timezone
consistent across requests and devices for predictable results.

A fresh learner gets an Empty Writing widget. Learners with submissions see their latest
status and any saved scores, even when Writing acceptance is disabled. A Queued, Processing or
Failed submission can appear with an older successful result. To open details, use the
submission ID from the relevant block with the existing Writing detail or result endpoint.
