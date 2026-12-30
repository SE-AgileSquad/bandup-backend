# Direct lesson selection for Reading questions

The separate Lesson Mapping page and its GET/PUT APIs are retired. Each Reading question
has zero or one optional lesson, selected in the same editor as its answer, explanation
and vocabulary. Several questions can share a lesson, and same-type questions may select
different lessons. No automatic type-level or error-pattern fallback is used.

## Search choices

`GET /api/admin/lessons/suggestions?questionType=TrueFalseNotGiven&search=given&page=1&pageSize=20`

Requires an active Admin or SuperAdmin. `questionType` is mandatory and accepts
`TrueFalseNotGiven`, `SentenceCompletion`, `SingleChoice`, `ShortAnswer` and `MatchingHeadings`.
The search is a case-insensitive substring of title, trimming surrounding whitespace;
blank search lists all eligible lessons. Only Published lessons matching that exact type
are returned. Pagination defaults to 20, max 100; order is sortOrder, title, then ID.
The response is the existing PagedResult of LessonSummary, including id and title.
Invalid/missing type or search over 320 characters returns 400. No matches returns items=[].
This is the dropdown API; the ordinary admin lesson list retains its general status filters.

## Save through the question API

POST `/api/admin/passages/{passageId}/questions` and
PUT `/api/admin/passages/{passageId}/questions/{questionId}` accept lessonId:

```json
{
  "type": "TrueFalseNotGiven",
  "prompt": "The gardens are funded.",
  "sortOrder": 1,
  "correctAnswer": "True",
  "explanation": "The text confirms this.",
  "evidenceSentence": "The gardens are funded.",
  "isVerified": true,
  "vocabularyIds": [],
  "lessonId": "019b0000-0000-7000-8000-000000000001"
}
```

PUT does not accept a type change (the existing question type is retained).
A newly selected lesson must exist, be Published and have the question's type. Invalid,
empty GUID, Draft, Archived or wrong-type selection returns 400 under lessonId, rolling
back the entire question operation. The same row locks used by lesson archive/edit guard
selection until the question write commits. lessonId=null clears the link; omission on PUT
also means no selected lesson, so the frontend must send the current value when retaining it.
An unchanged existing selection can be retained after the target is archived, allowing
unrelated draft edits; it is not eligible as a new selection.

Question GET and full admin Passage GET include lessonId. An archived selected lesson can
be loaded through the existing admin lesson detail route to display its title/status.
Draft question rules are unchanged. Changing the link invalidates verification; isVerified=true
in the same complete request re-verifies it. Passage revisions copy the link, and their
question IDs remain new. Lesson deletion is blocked while any question references it.
Changing a Draft lesson's type is blocked while a question references it.

## Learner consumers

Published, same-type linked lessons populate relatedLessonId in Reading questions and
submitted results, including correctly answered questions. Missing/archived links yield
null; historical global mappings do not fill the gap. A contextual link can still be
shown after the learner completes the lesson. Completion-aware recommendations are emitted
for mistakes only: Learn for an incomplete linked lesson, Review when the mistake is newer
than completion, otherwise no recommendation. New direct recommendations use reasonCode
QuestionMapping; the existing MistakeAfterCompletion reason is retained for revisit actions.

Dashboard suggestions consider only lessons linked to mistaken questions in the latest
submitted attempt. An unlinked question cannot borrow a lesson from another question of the
same type. The existing independent starter-lesson fallback remains when no linked lesson
is recommendable. My Mistakes retries and contextual Trainer use the same direct relation.

## Migration and compatibility

AddQuestionLessonLink adds nullable content.questions.lesson_id, an index and a restrictive
FK to learning.lessons. Existing questions remain null as requested; old defaults and
pattern mappings are not backfilled. Historical learning.lesson_map data remains unused.
Existing lesson content, examples, progress and trainer exercises are preserved.
Apply migrations explicitly before deploying the new runtime. No database update is run
by creating the migration files. The old admin page must be removed by the frontend.
