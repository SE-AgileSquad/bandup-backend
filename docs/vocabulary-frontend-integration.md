# Vocabulary frontend integration

Vocabulary routes use the signed-in learner and return `Cache-Control: no-store`. For
cookie-authenticated writes, send `X-Requested-With: bandup` and an `application/json` body.

## Saved cards

`POST /api/vocabulary/cards?timeZone=Asia%2FTehran` accepts this body.

```json
{"word":" nest ","contextSentence":"Birds build nests.","meaning":"a bird's home"}
```

`sourceQuestionId` is optional and must identify a published question in a published passage
when supplied. The word is trimmed and the context sentence is stored as supplied. Maximum
input lengths are 200 for `word`, 4000 for `contextSentence` and 500 for `meaning`.
Omitted, null and blank meanings are stored as null. A nonblank meaning is trimmed.
A successful response is 201 and includes the new card and review IDs.

```json
{"id":"018fa525-5529-7770-8df2-b455acbf0ce5","reviewId":"018fa525-5529-7770-8df2-b455acbf0ce6","dueDate":"2026-12-02","meaning":"a bird's home"}
```

Absent optional values are omitted in responses. Saving the same word for the same owner
still returns 409 and preserves the existing meaning, context and schedule.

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
      "createdAt": "2026-12-01T10:00:00+00:00"
    }
  ],
  "page": 1,
  "pageSize": 20,
  "totalCount": 1
}
```

`DELETE /api/vocabulary/cards/{cardId}` accepts `{}` for the cookie CSRF check.
It returns 204 and atomically removes the associated review. A missing or foreign card
returns 404. A concurrent review can succeed if it finishes first. Once deletion commits,
reviewing that ID returns 404.

After a refresh or sign-in, reload the saved card list and due queue for the current learner.
If a save response is lost, check the saved cards before submitting again. For a lost review
response, reload the due queue and dashboard counts before offering another completion.
The due queue supplies review IDs for cards that are ready to practice.

## Due reviews

Use `GET /api/vocabulary/reviews/due` for the paginated practice queue and
`POST /api/vocabulary/reviews/{reviewId}/complete` with `{"isCorrect":true}` or
`{"isCorrect":false}` to record an outcome. Reviewing early returns 409.
Creation, due selection and Leitner updates use the learner's IANA timezone from `timeZone`,
defaulting to UTC. The [Dashboard](dashboard/frontend-integration.md) uses that same calendar
for vocabulary counts and UTC for paraphrase counts.

The database upgrade adds nullable `vocabulary.vocab_cards.meaning` as `varchar(500)`.
Existing cards read with no meaning and keep their original schedules and uniqueness.
