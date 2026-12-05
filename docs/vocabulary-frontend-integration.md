# Learner word cards: shared catalog selection and personal review

All routes require an active session. Use `credentials: 'include'` across origins.
Mutations require JSON and `X-Requested-With: bandup`; send `{}` with DELETE.
Responses are private/no-store. User IDs are always derived from the session.

## Routes

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/vocabulary/catalog?search=laid&page=1&pageSize=20` | Active shared words available for Add Card |
| POST | `/api/vocabulary/cards?timeZone=Asia%2FTehran` | Add one existing word to my cards |
| GET | `/api/vocabulary/cards?page=1&pageSize=20` | My cards, with current review state |
| DELETE | `/api/vocabulary/cards/{cardId}` | Remove only my card and its schedule |
| GET | `/api/vocabulary/reviews/due?timeZone=Asia%2FTehran&page=1&pageSize=20` | My due/overdue queue |
| POST | `/api/vocabulary/reviews/{reviewId}/complete?timeZone=Asia%2FTehran` | Record remembered/missed |
| GET | `/api/vocabulary/summary?timeZone=Asia%2FTehran` | Counts, next review date and five level counts |

## Catalog and Add Card

Catalog search is a case-insensitive, literal substring of **word only**, trimming search
whitespace. `%` and `_` are literal. Default page size 20, max 100; order is word then ID.
Debounce dropdown search and reset to page 1 when the search changes.

Catalog items contain `id`, `word`, `paraphrase`, `contextSentence`, `isActive`, `isSaved`,
and nullable `cardId`. `isSaved`/`cardId` belong only to the current user. Saved words remain
visible in the catalog with that flag, allowing the frontend to show Added/disable Add.
Inactive words are not returned by catalog search.

POST accepts only existing catalog identity and optional Reading provenance:

```json
{
  "vocabularyId": "019b0000-0000-7000-8000-000000000001",
  "sourceQuestionId": "019b0000-0000-7000-8000-000000000002"
}
```

Omit sourceQuestionId when adding directly from the catalog. For Reading, the word must
be mapped to that exact question and the learner must have a Submitted attempt for its
passage version. This still works after that version is archived. Missing/inaccessible
sources return 404. Missing/empty vocabularyId returns 400. Word/context/meaning text and
sourceParaphrasePairId are no longer save inputs; a legacy text-only payload returns 400.
Additional text cannot create a word or modify the admin's content.

A successful add (including a duplicate) returns 201:

```json
{
  "id": "019b0000-0000-7000-8000-000000000003",
  "vocabularyId": "019b0000-0000-7000-8000-000000000001",
  "reviewId": "019b0000-0000-7000-8000-000000000004",
  "dueDate": "2026-12-06"
}
```

These IDs differ: vocabularyId identifies shared content; id/cardId identifies the user's
selection; reviewId identifies its schedule. DELETE takes **cardId**, completion takes
**reviewId**. Repeated/concurrent adds reuse the same card/review and preserve its level,
due date, streak and review history. A new selection starts in Level 1, due the next local
calendar day. Users can independently save the same shared word.

## Reading results

Submit/replay/GET Result now include `questions[].vocabulary`, always an array, with the
same catalog item fields. All words mapped by the admin are returned, including zero,
one or many. This is independent of evidenceSentence and works for Not Given too.
A user can select any subset; add each selected vocabularyId through POST /cards.
The response contains only the caller's saved status. It is not exposed by in-progress
question APIs. Dashboard latest-reading mistakes inherit the same word projection.

`paraphrasePairs` remains separate content for Reading explanation and Paraphrase Trainer;
it no longer supplies IDs to Add Card. The selected word's own shared contextSentence and
paraphrase are used, not copied from the full passage body or an explanation pair.
Inactive mapped words remain visible in results with isActive=false. Existing savers can
continue reviewing them and duplicate saves still succeed; new saves are refused.

## My cards and due queue

My card items retain `id`, `word`, `contextSentence`, `sourceQuestionId`, `meaning`,
`createdAt`, and `paraphrase`, and add `vocabularyId`, `reviewId`, `dueDate`, `leitnerBox`,
`streakCorrect`. Current shared word/paraphrase/context are read live, so admin edits are
reflected without resetting the learner's schedule. `meaning` is retained for legacy cards;
new catalog content uses the admin-defined paraphrase rather than a separate meaning field.

Due items contain `id` (= reviewId), `vocabCardId` (= personal cardId), `vocabularyId`,
`word`, `contextSentence`, `paraphrase`, `dueDate`, `leitnerBox`, ordered by dueDate then
reviewId. Overdue cards are included. Refresh page 1 after completion or maintain the fetched
queue locally: advancing a page while the due set shrinks can skip cards.
Front/back flipping and plant illustrations are frontend state, not backend mutations.

POST completion body:

```json
{ "isCorrect": true }
```

True advances one level up to 5; false resets to Level 1. Intervals are 1, 2, 4, 8, 16
calendar days. Responses contain reviewId, leitnerBox, dueDate, streakCorrect and
lastReviewedAt. Early completion returns 409; a missing/foreign review returns 404.
Use the same optional IANA timeZone for add, queue, completion, summary and dashboard.
Omission defaults to UTC. Invalid/empty/duplicate timezone parameters return 400.

Optional `Idempotency-Key`: one nonblank value up to 100 characters. Generate it once for
a deliberate review action and reuse on network retry. Reusing the same key with the same
review/outcome/timezone returns the original response; changed inputs return 409. Without
a key, each due completion records an event. Retries never inflate counts. History and
replay survive personal card deletion; a fresh call against its deleted review returns 404.

## Summary and page states

Summary returns `totalCards`, `dueCount`, nullable `nextReviewDate`, `reviewedToday`,
`rememberedToday`, `missedToday`, and five `levels` entries:
`{ level, intervalDays, cardCount }`. Counts describe the caller's vocabulary cards only;
Paraphrase Trainer completions do not enter these daily counts.

- dueCount > 0: show the due queue.
- dueCount == 0: show All caught up and nextReviewDate, or an empty-library state if totalCards is 0.
- All cards uses GET /cards and exposes Delete using personal id.
- Review-complete session totals can be counted locally from successful deliberate actions;
  reviewedToday/rememberedToday/missedToday are **daily**, not browser-session totals.
- Level counts are the current library distribution; images for levels 1–5 are static frontend assets.

## Refresh after mutations

After add/delete, refresh or invalidate the personal cards, catalog search results, vocabulary
summary, due queue, dashboard summary/reviews, current Reading result and latest-reading
widget. Their isSaved/cardId fields are user state, not immutable question metadata.
After review completion, refresh the queue, personal review state, vocabulary summary and
dashboard summary/reviews. Scope client query caches by the signed-in user and clear them
on sign-out/account switch. Reading result and submission responses also use no-store;
that header does not invalidate a frontend's own in-memory query cache automatically.

## Deletion, admin changes and migration

DELETE removes only the caller's selection, cascades its schedule and detaches immutable
review history. It never removes the shared word or another user's card. Re-adding later
creates a new Level-1 schedule while historical events remain. Admin deletion of a word
referenced by any saved card deactivates it; existing saved content remains reviewable.

Migration `LinkUserCardsToVocabularyCatalog` adds a nullable vocabulary_id to existing
personal cards with a restrictive word FK and unique (user_id,vocabulary_id) index. Old
cards stay private legacy cards with null vocabularyId; no personal words are automatically
published into the shared catalog. Their schedules, IDs and history remain available.
The legacy text uniqueness index applies only to legacy cards, preventing a shared rename
from colliding with old snapshot text. New saves always link a catalog ID.

Review events record their Vocab/Paraphrase item type. Migration backfills it from surviving
review targets; old events whose target was already deleted retain unknown/null type and
are excluded from the new typed daily word summary. Existing dashboard weekly history
counts remain unchanged. Apply migrations through the existing deployment workflow.
