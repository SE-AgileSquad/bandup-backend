# Retired admin Lesson Mapping page

`GET` and `PUT /api/admin/lesson-mappings` have been removed and return 404.
There is no global default lesson per question type or per error pattern in the runtime
recommendation flow anymore. The frontend should remove that tab.

Select a lesson directly in the Reading question editor through `lessonId` in the same
question create/edit request. Search choices with
`GET /api/admin/lessons/suggestions?questionType=TrueFalseNotGiven&search=given&page=1&pageSize=20`.
See [direct question lesson links](question-lesson-links-api.md) for the full contract.

Historical `learning.lesson_map` rows are retained as legacy data and are not read by
recommendations or copied onto existing questions. No new import creates these global
mapping rows. Their references do not prevent deleting an otherwise unused lesson; that
legacy configuration is cleaned up in the same deletion transaction. Learner progress and
active question references still protect a lesson from permanent deletion.
