# Vocabulary and Reading save integration

All routes require an active signed-in learner's access cookie. For browser mutations send
`Content-Type: application/json` and `X-Requested-With: bandup`, using `credentials: 'include'`
when API and frontend origins differ. No user ID is accepted from the client. Saved cards,
queues, completion keys, events and dashboard statistics are scoped to the signed-in owner.

## Save an expression or an approved Reading pair

`POST /api/vocabulary/cards?timeZone=Asia%2FTehran`

Manual saves retain the existing fields and accept an optional paraphrase:

```json
{
  "word": "laid off",
  "contextSentence": "Some staff were laid off when the factory closed.",
  "paraphrase": "made redundant"
}
```

`sourceQuestionId` remains optional. When supplied for a manual save, it must refer to a
question in a currently Published passage. `paraphrase` may be omitted, null or blank;
blank values normalize to null. The expression is trimmed, compared case-insensitively
within the owner, and stored with its original display casing. Do not collapse internal
whitespace or apply different client-side deduplication rules.

Reading results and dashboard latest-reading previews expose only Approved paraphrase
pairs in `questions[].paraphrasePairs` / `mistakes[].paraphrasePairs`. Each pair now includes
`id`, `sourceSentence` (the original expression) and `equivalentSentence` (the paraphrase).
The full Reading result already contains `passageBody` and `passageVersion` for its exact
passage. Use the stable pair ID for Save:

```json
{
  "sourceParaphrasePairId": "018fa525-5529-7770-8df2-b455acbf0ce9"
}
```

For this mode, word/contextSentence/paraphrase may be omitted. The backend reads the approved
source and copies sourceSentence into word, equivalentSentence into paraphrase, and the exact
version's passage body into contextSentence. Supplied copies of those fields are ignored.
If sourceQuestionId is supplied too, it must match the pair. Save is available even when
evidenceSentence is absent, including Not Given questions; an evidence sentence is not the
source of this approved content.

The caller must have a Submitted attempt for the linked passage. Draft/unapproved pairs,
unpublished questions, missing IDs and another learner's inaccessible result source return
404. This prevents guessing a source ID from revealing answer-related content during an open
attempt. The exact archived passage version remains usable for a learner's submitted result.

A successful save returns 201, including a duplicate save, with:

```json
{
  "id": "018fa525-5529-7770-8df2-b455acbf0ce1",
  "reviewId": "018fa525-5529-7770-8df2-b455acbf0ce2",
  "dueDate": "2026-12-02"
}
```

Repeated/concurrent saves resolve to the same owner/card and review IDs. A duplicate with a
nonblank paraphrase fills a missing paraphrase only; it never replaces an existing one,
changes the saved context, resets a Leitner box/streak, changes dueDate or creates history.
New cards retain the existing initial one-day scheduling rule in the supplied learner timezone.

## Queue and review completion

`GET /api/vocabulary/reviews/due?timeZone=Asia%2FTehran&page=1&pageSize=20` retains its existing
paging, dueDate-then-review-ID order, overdue eligibility and future-card exclusion. Each
item additionally returns `paraphrase`, explicitly null when absent. Other fields remain
`id`, `vocabCardId`, `word`, `contextSentence`, `dueDate` and `leitnerBox`.

`POST /api/vocabulary/reviews/{reviewId}/complete?timeZone=Asia%2FTehran`

```http
Content-Type: application/json
X-Requested-With: bandup
Idempotency-Key: 8eb047c0-216c-42d7-9e8c-570aa2480bc9
```

```json
{ "isCorrect": true }
```

The outcome is required; false is a genuine incorrect review. The optional key is one
nonblank opaque string up to 100 characters. Generate one per intended completion, retain
the exact key, review ID, outcome and timezone across network retries, and use a new key for
a later review. UUID strings are convenient but not required. Duplicate/blank/oversized
headers return 400. A reused key with a different review, outcome or resolved timezone
returns 409. Keys are scoped to the owner, not globally.

Both the first completion and a matching retry return 200 with the existing response fields:
`id`, `leitnerBox`, `dueDate`, `streakCorrect`, `lastReviewedAt`. A matching retry returns the
original persisted snapshot, even after subsequent genuine reviews; it does not overwrite
the current schedule. There is no replay flag or new history entry. Calls without a key
keep the existing behavior: only due reviews can complete, so an immediate duplicate gets
409. A new review of the same card after its next due date is counted as another completion.

Each accepted completion updates the schedule and inserts ReviewEvent atomically. Failed
transactions change neither. Idempotency and history begin with this migration; no count
is inferred or backfilled from the old last-reviewed timestamp.

## Dashboard

`capabilities.reviewHistory` is true with the live Vocabulary projection registered.
`GET /api/dashboard/reviews` supplies dueCount (including overdue cards), reviewedThisWeek
(both outcomes and genuine repeats, excluding retries), and up to four previewItems ordered
by dueDate then reviewId. Count and preview use the same PostgreSQL repeatable-read snapshot
and the exact queue eligibility. The weekly range is inclusive on both ends:
`ReviewedAtUtc >= weekStartUtc && ReviewedAtUtc <= cutoffUtc`. The cutoff is the response's
`context.generatedAt`; timezone/week boundaries are owned by Dashboard.

Ready means either count is positive. If dueCount is zero but reviewedThisWeek is positive,
previewItems is `[]`. Empty means both counts are zero and widget data is null. A failure
reading this widget does not require querying history from the dashboard summary. The
summary keeps using the existing activity read to select ReviewVocabulary when cards are due.

## Migration and validation

`AddVocabularyReviewHistory` adds nullable vocab_cards.paraphrase, a case-insensitive citext
word column, ReviewEvent history/snapshots and owner-scoped indexes/foreign keys. Legacy
case/space variants are merged into the oldest card and its stable review ID. Its schedule
is copied from the most recently reviewed variant; if the oldest card lacks a review, one
existing duplicate review is reassigned first. Other users' cards are independent. Redundant
legacy card/review rows are removed; Down cannot recreate those duplicates. No existing
review events are synthesized. New and duplicate saves preserve a valid existing schedule.
The legacy merge takes table locks before reading schedules, so concurrent old-version
writes cannot change the captured schedule during the merge. Run it through the coordinated
deployment migration step; these tables are locked until that migration transaction commits.

Apply the migration through the team's shared-database deployment process. Backend tests
use disposable PostgreSQL/Redis/RabbitMQ containers and never apply it to the shared server.
For joint frontend acceptance: save an approved item twice, ensure identical IDs, complete
one due review, retry with the same key, and verify dueCount -1 / reviewedThisWeek +1 exactly
once. Exercise both outcomes and a real later review, plus a question without evidence.

Implementation references: [citext](https://www.postgresql.org/docs/17/citext.html) and
[repeatable-read isolation](https://www.postgresql.org/docs/17/sql-set-transaction.html).
