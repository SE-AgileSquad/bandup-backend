# Vocabulary and Reading save integration

Vocabulary routes use the active signed-in learner and return Cache-Control: no-store. For browser mutations send
`Content-Type: application/json` and `X-Requested-With: bandup`, using `credentials: 'include'`
when API and frontend origins differ. No user ID is accepted from the client. Saved cards,
queues, completion keys, events and dashboard statistics are scoped to the signed-in owner.

## Save an expression or an approved Reading pair

`POST /api/vocabulary/cards?timeZone=Asia%2FTehran`

Manual saves accept optional meaning and paraphrase fields.

```json
{
  "word": "laid off",
  "contextSentence": "Some staff were laid off when the factory closed.",
  "meaning": "dismissed from a job",
  "paraphrase": "made redundant"
}
```

`sourceQuestionId` remains optional. When supplied for a manual save, it must refer to a
question in a currently Published passage. `paraphrase` may be omitted, null or blank;
blank values normalize to null. The expression is trimmed, compared case-insensitively
within the owner, and stored with its original display casing. Do not collapse internal
whitespace or apply different client-side deduplication rules. Manual words and context sentences
are limited to 200 and 4000 characters. Meaning is limited to 500 characters, trimmed when
nonblank and treated as absent when omitted, null or blank.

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
Meaning can be supplied independently. If sourceQuestionId is supplied too, it must match the pair. Save is available even when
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
  "dueDate": "2026-12-02",
  "meaning": "dismissed from a job"
}
```

Repeated or concurrent saves return the same card and review IDs and the current due date.
A duplicate can fill a missing paraphrase or meaning. Attempting to replace a different stored
meaning returns 409. Successful duplicates preserve the stored word, context, source question
and schedule. New cards start with the one-day schedule in the supplied learner timezone.
Read the optional meaning in the response when present. Reading Learning Loop clients that used
409 to detect every duplicate must now treat 201 as a successful save of either a new or existing card.

## List and delete cards

`GET /api/vocabulary/cards?page=1&pageSize=20` returns the existing paging envelope, ordered
by creation time and then ID, both descending. Page size is bounded from 1 to 100. For example:

```json
{
  "items": [
    {
      "id": "018fa525-5529-7770-8df2-b455acbf0ce5",
      "word": "nest",
      "contextSentence": "Birds build nests.",
      "meaning": "a bird's home",
      "paraphrase": "a shelter birds build",
      "createdAt": "2026-12-01T10:00:00+00:00"
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1
}
```

`DELETE /api/vocabulary/cards/{cardId}` accepts `{}` for the cookie CSRF check.
It returns 204 and atomically removes the card and its schedule. A missing or foreign card
returns 404. A concurrent completion that commits first remains in weekly history.
After deletion, a fresh completion returns 404, while a matching retry with the original
Idempotency-Key still returns its saved receipt. Saving the expression again creates a fresh card
and schedule. Reload the lists and queues for the current learner after refreshing or signing in.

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

Each accepted completion updates the schedule and records an event in one transaction. Trainer
answers also create one event when they apply SRS, including first enrollment. Regular practice
on an existing schedule, stale answers, replays and failed requests leave history unchanged.
Trainer answer keys remain session-scoped. The Vocabulary idempotency key is owner-scoped.

## Dashboard

`capabilities.reviewHistory` is true with the live Vocabulary projection registered.
`GET /api/dashboard/reviews` supplies separate vocabulary and paraphrase due counts and their sum.
The legacy dueCount still means vocabulary only. reviewedThisWeek includes persisted SRS
completions from both queues, with both outcomes and genuine repeats counted once. Up to four
vocabulary preview items are ordered by dueDate then reviewId. Both due counts, the preview and
weekly history use the same PostgreSQL repeatable-read snapshot. The weekly range is inclusive on both ends:
`ReviewedAtUtc >= weekStartUtc && ReviewedAtUtc <= cutoffUtc`. The cutoff is the response's
`context.generatedAt`; timezone/week boundaries are owned by Dashboard.

Ready means totalDueCount or reviewedThisWeek is positive. With zero vocabulary due items,
previewItems is `[]`. Empty means both queues and weekly history are empty and widget data is null. A failure
reading this widget does not require querying history from the dashboard summary. Next actions
use the relevant due queue. A history-only widget does not itself produce a review action.

## Migration and validation

`AddVocabularyReviewHistory` adds nullable vocab_cards.paraphrase, a case-insensitive citext
word column, ReviewEvent history/snapshots and owner-scoped indexes/foreign keys. Legacy
case/space variants are merged into the oldest card and its stable review ID. Its schedule
is copied from the most recently reviewed variant; if the oldest card lacks a review, one
existing duplicate review is reassigned first. Other users' cards are independent. Redundant
legacy card/review rows are removed; Down cannot recreate those duplicates. No existing
review events are synthesized from legacy schedule timestamps or Trainer answer receipts.
On an upgrade from Reading Learning Loop, a preparatory migration fills a missing canonical
meaning from the oldest variant with a meaning before the original deduplication runs.
The final migration keeps the original event review ID and owner, with a nullable link to the
current schedule. Deletion clears that link. Rollback to the old constraint requires all
event review IDs to still have their original schedule.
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
