# Admin vocabulary catalog

Shared admin-authored words live in `vocabulary.words`, without user_id. Learner selections
live separately in `vocabulary.vocab_cards`, referencing words through vocabulary_id.
Legacy personal cards remain private and retain their existing schedules/history.
See [learner vocabulary contract](vocabulary-frontend-integration.md) for catalog search,
ID-only selection, Reading results and personal review. Existing Paraphrase exercises
remain a separate feature.

## Authorization and routes

All routes require an active Admin or SuperAdmin, using the existing session cookie.
Anonymous requests return 401 and ordinary users receive 403. Authenticated mutations
require JSON and `X-Requested-With: bandup`; send `{}` with DELETE.

| Method | Route | Response |
|---|---|---|
| GET | `/api/admin/vocabulary?page=1&pageSize=20&search=laid` | Paged word list, 200 |
| POST | `/api/admin/vocabulary` | `{ "id": "..." }` with Location, 201 |
| GET | `/api/admin/vocabulary/{vocabularyId}` | Word details, 200 |
| PUT | `/api/admin/vocabulary/{vocabularyId}` | Update, 204 |
| DELETE | `/api/admin/vocabulary/{vocabularyId}` | Delete or deactivate, 204 |

Create and update accept the same body. All three fields are required, nonblank and trimmed.
The context is a shared example belonging to the word, not to an individual question.

```json
{
  "word": "laid off",
  "paraphrase": "made redundant",
  "contextSentence": "Some workers were laid off when the factory closed."
}
```

List and details return `id`, `word`, `paraphrase`, `contextSentence`, `isActive`,
`createdAt` and `updatedAt`. Search matches a literal substring of **word only**, ignoring
case and surrounding search whitespace. `%` and `_` are literal characters. The same paged
API supplies dropdown options. Debounce input and reset to page 1 when the search changes.
Paging follows the existing defaults (20, max 100), ordered by word then ID.

Word uniqueness is global and case-insensitive, after trimming. Duplicate create/rename
returns 409, including a spelling already reserved by an inactive word. Missing IDs return
404, invalid fields 400. Content edits preserve isActive; no activation workflow is introduced.

List excludes inactive words by default. `includeInactive=true` includes them for admin
management. GET by ID still returns inactive words so existing selections can be displayed.

DELETE physically removes an unreferenced catalog word. If any question references it,
it marks the word inactive, preserving all links. Repeating deletion while it remains
referenced succeeds. Once all references are removed, DELETE can physically remove it.
Saved personal cards also count as references: a word selected by any learner is deactivated,
not physically deleted, even when it has no question mappings.

## Question vocabulary mapping

Existing admin question POST/PUT accept optional `vocabularyIds` alongside the question,
answer, explanation and verification fields. Mapping is committed in the same transaction.
Every supplied ID must exist, must not be empty and must not be duplicated.
Newly added links must target active words. Invalid lists return 400 under `vocabularyIds`
and roll back the entire question operation, including answer/explanation changes.

```json
{
  "type": "TrueFalseNotGiven",
  "prompt": "All workers kept their jobs.",
  "sortOrder": 1,
  "correctAnswer": "False",
  "explanation": "Some workers lost their jobs.",
  "evidenceSentence": "Some workers were laid off when the factory closed.",
  "isVerified": true,
  "vocabularyIds": ["019b0000-0000-7000-8000-000000000001"]
}
```

- Create: omitted/null/[] means no links.
- Edit: an array replaces the selection; [] clears all links. Omitted/null preserves the
  existing selection, allowing existing admin clients to keep working safely.
- Existing inactive links can be retained or removed, but cannot be newly added elsewhere
  or re-added after removal.
- Question GET and full admin Passage GET include `vocabularyIds` (always an array).
  Use catalog GET to resolve an inactive selected word when it is absent from dropdown results.
- Questions in Published/Archived passages remain immutable; create a revision first.
- A revision copies all links, including inactive ones, to its new question IDs.
- Changing the linked set invalidates answer-key verification. `isVerified=true` in the same
  valid question PUT reviews the complete updated content again; otherwise it stays unverified.
- Question deletion cascades its mapping rows; it does not delete catalog words.

The join table is `content.question_vocabulary`, with composite primary key
`(question_id, vocabulary_id)`, a reverse vocabulary index and restrictive word foreign key.
Concurrent mapping and word deletion are serialized by word row locks, keeping the active
check and reference check consistent until commit.

## Migration

`AddAdminVocabularyCatalog` adds only the shared catalog and join table. It does not remove
personal cards, user IDs from review records, existing paraphrase pairs, or review history.
Apply with the existing migration workflow. No shared or developer database is automatically
migrated by this implementation.
