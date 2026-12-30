using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Content.Admin.EditQuestion;

public sealed class EditQuestionHandler(IAdminPassageStore store, ICurrentUser currentUser, TimeProvider clock,
    BandUp.Application.Features.Vocabulary.Admin.IAdminVocabularyStore vocabularyStore,
    BandUp.Application.Features.Learning.Admin.IAdminLessonStore lessonStore)
    : ICommandHandler<EditQuestionCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(EditQuestionCommand command, CancellationToken cancellationToken)
    {
        var draft = await AdminDraftQuestion.LoadAsync(store, command.PassageId, command.QuestionId, cancellationToken);
        if (draft.IsFailure)
        {
            return Result<bool>.Failure(draft.Error!);
        }
        var (passage, question) = draft.Value;
        Result<bool> mapped = await AdminQuestionVocabulary.ApplyAsync(question, command.Input.VocabularyIds,
            vocabularyStore, cancellationToken);
        if (mapped.IsFailure)
        {
            return mapped;
        }
        var linked = await AdminQuestionLesson.ApplyAsync(question, command.Input.LessonId, lessonStore, cancellationToken);
        return linked.IsFailure ? linked : AdminQuestionContent.Apply(passage, question, command.Input, currentUser, clock);
    }
}
