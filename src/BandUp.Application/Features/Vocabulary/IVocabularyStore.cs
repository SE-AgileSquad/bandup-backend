using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary;

public interface IVocabularyStore
{
    Task<VocabularyDashboardActivityDto> GetDashboardActivityAsync(
        Guid userId, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken);

    Task<bool> LockOwnerAsync(Guid userId, CancellationToken cancellationToken);
    Task<OwnedVocabularyCard?> FindCardAsync(Guid userId, string word, CancellationToken cancellationToken);
    Task<ApprovedVocabularySource?> GetApprovedSourceAsync(Guid userId, Guid pairId, CancellationToken cancellationToken);
    Task<bool> PublishedQuestionExistsAsync(Guid questionId, CancellationToken cancellationToken);
    void AddCard(VocabCard card);
    void AddReview(ReviewItem review);
    Task<PagedResult<VocabCardDto>> ListCardsAsync(Guid userId, PageRequest page, CancellationToken cancellationToken);
    Task<bool> DeleteCardAsync(Guid userId, Guid cardId, CancellationToken cancellationToken);
    Task<PagedResult<DueVocabularyReviewDto>> ListDueAsync(
        Guid userId, DateOnly today, DateTimeOffset now, PageRequest page, CancellationToken cancellationToken);
    Task<ReviewItem?> LoadReviewForUpdateAsync(Guid userId, Guid reviewId, CancellationToken cancellationToken);
    Task<ReviewEvent?> FindReviewEventAsync(Guid userId, string key, CancellationToken cancellationToken);
    void AddReviewEvent(ReviewEvent reviewEvent);
}

public sealed record OwnedVocabularyCard(VocabCard Card, ReviewItem? Review);
public sealed record ApprovedVocabularySource(Guid QuestionId, string Word, string Paraphrase, string ContextSentence);
