# Admin lesson mappings API

The admin Lesson mapping page manages a default lesson per Reading question type and optional
exact error-pattern mappings. Review and Dashboard use the same published mappings.

Both routes require a currently active Admin or SuperAdmin. Anonymous and inactive accounts
receive 401; ordinary users receive 403. PUT requires JSON and `X-Requested-With: bandup`.

## Load the page

`GET /api/admin/lesson-mappings` — endpoint name `Admin_GetLessonMappings`, 200.

Returns an array with one row per supported question type, including unconfigured types:

```json
[
  {
    "questionType": "TrueFalseNotGiven",
    "selectedLesson": {
      "id": "019b0000-0000-7000-8000-000000000001",
      "title": "Not Given vs False",
      "status": "Published"
    },
    "options": [
      { "id": "019b0000-0000-7000-8000-000000000001", "title": "Not Given vs False" }
    ],
    "isEnabled": true,
    "supportedErrorPatterns": [
      "TrueAsFalse", "TrueAsNotGiven", "FalseAsTrue", "FalseAsNotGiven",
      "NotGivenAsTrue", "NotGivenAsFalse", "InvalidTfngAnswer"
    ],
    "patternMappings": [
      {
        "errorPattern": "NotGivenAsFalse",
        "selectedLesson": {
          "id": "019b0000-0000-7000-8000-000000000001",
          "title": "Not Given vs False",
          "status": "Published"
        },
        "isEnabled": true
      }
    ]
  },
  {
    "questionType": "SentenceCompletion",
    "selectedLesson": null,
    "options": [],
    "isEnabled": false,
    "supportedErrorPatterns": ["IncorrectCompletion"],
    "patternMappings": []
  }
]
```

Options contain every Published lesson of that row's question type, ordered by lesson sort
order, title, then ID. No pagination is needed for these dropdowns. If there are no eligible
lessons, options is empty. A missing mapping has selectedLesson null and isEnabled false.
An existing mapping to an Archived (or legacy Draft) lesson remains visible with its status,
but isEnabled is false and that lesson is absent from options. The same rules apply to saved
pattern mappings. Review and Dashboard ignore unavailable targets when resolving a recommendation.
Each row retains its existing default selection and exposes supported codes and saved pattern
mappings separately, ordered by diagnostic enum order. An unanswered item can use a type
default without implying a specific misunderstanding.

The page's example question numbers and preview sentence are presentation copy, not actual
learner mistakes or an additional backend setting. The frontend can link selectedLesson.id
to the existing admin lesson details endpoint.

## Save defaults or patch pattern mappings

`PUT /api/admin/lesson-mappings` — endpoint name `Admin_SaveLessonMappings`, 204.

```json
{
  "mappings": [
    { "questionType": "TrueFalseNotGiven", "lessonId": "019b0000-0000-7000-8000-000000000001" },
    { "questionType": "SentenceCompletion", "lessonId": null }
  ]
}
```

When supplied, `mappings` still requires both supported types exactly once, in either order.
`lessonId: null` clears that default. The optional `patternMappings` array patches only the
listed keys and can be sent by itself.

```json
{
  "patternMappings": [
    {
      "questionType": "TrueFalseNotGiven",
      "errorPattern": "NotGivenAsFalse",
      "lessonId": "019b0000-0000-7000-8000-000000000001"
    },
    {
      "questionType": "SentenceCompletion",
      "errorPattern": "IncorrectCompletion",
      "lessonId": null
    }
  ]
}
```

In the patch, `lessonId: null` deletes the exact mapping. A non-null ID must reference a
published lesson of the same type. Each pattern must belong to `supportedErrorPatterns`.
`InvalidTfngAnswer` represents an invalid input format. Empty GUIDs, missing updates,
invalid type/pattern pairs, duplicate keys and incomplete default sets return 400 with
ProblemDetails. Invalid lesson selections produce field errors such as
`patternMappings[0].lessonId` and leave the whole save unapplied.

Saving uses the existing rows in `learning.lesson_map`. A legacy default-only request
leaves all pattern mappings intact. Unlisted pattern keys remain intact on a patch.
Repeating a save does not create duplicates or change mapping IDs.
All selections commit atomically. An advisory transaction lock serializes concurrent saves,
including initial creation. Selected lesson rows are locked in ID order, using the same row
locks as admin lesson editing/archiving. Concurrent valid saves use last-committed-save wins
for the supplied keys.

## Database

No new table, column, migration, seed or development-database update is required. The existing
unique index on question type and error pattern (NULLS NOT DISTINCT) and foreign key are reused.
