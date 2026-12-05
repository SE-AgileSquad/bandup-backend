using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.Admin;
using BandUp.Domain.Content;

namespace BandUp.Application.Features.Content.Admin;

internal static class AdminQuestionVocabulary
{
    internal static async Task<Result<bool>> ApplyAsync(Question question, Guid[]? ids,
        IAdminVocabularyStore store, CancellationToken cancellationToken)
    {
        // Omitted/null preserves existing links for compatibility; [] explicitly clears them.
        if (ids is null)
        {
            return Result<bool>.Success(true);
        }
        Guid[] retained = question.VocabularyLinks.Select(link => link.VocabularyId).ToArray();
        if (!await store.CanMapAsync(ids, retained, cancellationToken))
        {
            return Result<bool>.Failure(Error.Validation(new Dictionary<string, string[]>
            {
                ["vocabularyIds"] = ["All vocabulary IDs must exist. Inactive words cannot be newly linked."],
            }));
        }
        question.SetVocabulary(ids);
        return Result<bool>.Success(true);
    }
}
