using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Content.Admin.EditQuestion;

public sealed class EditQuestionHandler(IAdminPassageStore store, ICurrentUser currentUser, TimeProvider clock,
    BandUp.Application.Features.Vocabulary.Admin.IAdminVocabularyStore vocabularyStore)
    : ICommandHandler<EditQuestionCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(EditQuestionCommand command, CancellationToken cancellationToken)
    {
        var draft = await AdminDraftQuestion.LoadAsync(store, command.PassageId, command.QuestionId, cancellationToken);
        if (draft.IsFailure)
        {
            return Result<bool>.Failure(draft.Error!);
        }
        Result<bool> mapped = await AdminQuestionVocabulary.ApplyAsync(draft.Value, command.Input.VocabularyIds,
            vocabularyStore, cancellationToken);
        return mapped.IsFailure ? mapped : AdminQuestionContent.Apply(draft.Value, command.Input, currentUser, clock);
    }
}
