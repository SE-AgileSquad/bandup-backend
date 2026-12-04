using System.Data;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Application.Features.Vocabulary.Trainer;
using BandUp.Domain.Content;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfVocabularyStore(BandUpDbContext context) : IVocabularyStore, IVocabularyDashboardQueries
{
    public bool HasReviewHistory => false;

    public Task<int> CountDueParaphrasesAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        ParaphraseExerciseContent.DueReviews(context, userId, ParaphraseReviewCalendar.DateAt(now))
            .CountAsync(cancellationToken);

    public async Task<VocabularyDashboardReviewsDto> GetReviewsAsync(Guid userId, DateOnly localToday,
        DateTimeOffset weekStartUtc, DateTimeOffset cutoffUtc, int previewLimit, CancellationToken cancellationToken)
    {
        await using var snapshot = await context.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        var due = DueReviews(userId, localToday, cutoffUtc);
        int vocabulary = await due.CountAsync(cancellationToken);
        int paraphrases = await CountDueParaphrasesAsync(userId, cutoffUtc, cancellationToken);
        var preview = await due.Take(previewLimit)
            .Select(item => new VocabularyDashboardReviewItemDto(item.Id, item.Word, null, item.DueDate))
            .ToListAsync(cancellationToken);
        await snapshot.CommitAsync(cancellationToken);
        // Only the latest review is stored, so exact weekly completion history is unavailable.
        return new(vocabulary, 0, preview) { DueParaphraseCount = paraphrases };
    }

    public async Task<VocabularyDashboardActivityDto> GetDashboardActivityAsync(
        Guid userId, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool hasDue = await DueReviews(userId, today, now).AnyAsync(cancellationToken);
        bool hasCards = hasDue || await context.VocabCards.AsNoTracking()
            .AnyAsync(card => card.UserId == userId && card.CreatedAt <= now, cancellationToken);
        return new(hasCards, hasDue);
    }

    public async Task<bool> LockCardCreationAsync(Guid userId, CancellationToken cancellationToken)
    {
        // Serialize duplicate checks for one owner through the command transaction.
        List<Guid> users = await context.Database.SqlQuery<Guid>(
            $"SELECT id FROM identity.users WHERE id = {userId} AND is_active FOR NO KEY UPDATE")
            .ToListAsync(cancellationToken);
        return users.Count == 1;
    }

    public Task<bool> WordExistsAsync(Guid userId, string word, CancellationToken cancellationToken) =>
        context.VocabCards.AnyAsync(card => card.UserId == userId && card.Word == word, cancellationToken);

    public Task<bool> PublishedQuestionExistsAsync(Guid questionId, CancellationToken cancellationToken) =>
        (from question in context.Questions
         join passage in context.Passages on question.PassageId equals passage.Id
         where question.Id == questionId && question.Status == QuestionStatus.Published
             && passage.Status == PassageStatus.Published
         select question.Id).AnyAsync(cancellationToken);

    public void Add(VocabCard card, ReviewItem review)
    {
        context.VocabCards.Add(card);
        context.ReviewItems.Add(review);
    }

    public async Task<PagedResult<VocabCardDto>> ListCardsAsync(
        Guid userId, PageRequest page, CancellationToken cancellationToken)
    {
        await using var snapshot = await context.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        var result = await EfStoreOperations.ReadPageAsync(context.VocabCards.AsNoTracking()
            .Where(card => card.UserId == userId)
            .OrderByDescending(card => card.CreatedAt).ThenByDescending(card => card.Id)
            .Select(card => new VocabCardDto(card.Id, card.Word, card.ContextSentence, card.SourceQuestionId,
                card.Meaning, card.CreatedAt)), page, cancellationToken);
        await snapshot.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<bool> DeleteCardAsync(Guid userId, Guid cardId, CancellationToken cancellationToken) =>
        // The composite foreign key cascades to the review and waits for a concurrent review lock.
        await context.VocabCards.Where(card => card.UserId == userId && card.Id == cardId)
            .ExecuteDeleteAsync(cancellationToken) == 1;

    public Task<PagedResult<DueVocabularyReviewDto>> ListDueAsync(
        Guid userId, DateOnly today, DateTimeOffset now, PageRequest page, CancellationToken cancellationToken) =>
        EfStoreOperations.ReadPageAsync(DueReviews(userId, today, now), page, cancellationToken);

    private IQueryable<DueVocabularyReviewDto> DueReviews(Guid userId, DateOnly today, DateTimeOffset now) =>
        from review in context.ReviewItems.AsNoTracking()
        join card in context.VocabCards.AsNoTracking()
            on new { review.UserId, Id = review.VocabCardId } equals new { card.UserId, Id = (Guid?)card.Id }
        where review.UserId == userId && review.ItemType == ReviewItemType.Vocab
            && review.DueDate <= today && card.CreatedAt <= now
        orderby review.DueDate, review.Id
        select new DueVocabularyReviewDto(
            review.Id, card.Id, card.Word, card.ContextSentence, review.DueDate, review.LeitnerBox);

    public async Task<ReviewItem?> LoadReviewForUpdateAsync(
        Guid userId, Guid reviewId, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM vocabulary.review_items
            WHERE id = {reviewId} AND user_id = {userId} AND item_type = {nameof(ReviewItemType.Vocab)}
            FOR UPDATE
            """, cancellationToken);
        return await context.ReviewItems.SingleOrDefaultAsync(
            review => review.Id == reviewId && review.UserId == userId && review.ItemType == ReviewItemType.Vocab,
            cancellationToken);
    }
}
