using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary;

public interface IVocabularyStore
{
    Task<VocabularyDashboardActivityDto> GetDashboardActivityAsync(
        Guid userId, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken);

    Task<bool> LockCardCreationAsync(Guid userId, CancellationToken cancellationToken);
    Task<bool> WordExistsAsync(Guid userId, string word, CancellationToken cancellationToken);
    Task<bool> PublishedQuestionExistsAsync(Guid questionId, CancellationToken cancellationToken);
    void Add(VocabCard card, ReviewItem review);
    Task<PagedResult<VocabCardDto>> ListCardsAsync(Guid userId, PageRequest page, CancellationToken cancellationToken);
    Task<bool> DeleteCardAsync(Guid userId, Guid cardId, CancellationToken cancellationToken);
    Task<PagedResult<DueVocabularyReviewDto>> ListDueAsync(
        Guid userId, DateOnly today, DateTimeOffset now, PageRequest page, CancellationToken cancellationToken);
    Task<ReviewItem?> LoadReviewForUpdateAsync(Guid userId, Guid reviewId, CancellationToken cancellationToken);
}
