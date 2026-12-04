using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.ListCards;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfVocabularyStore(BandUpDbContext context) : IVocabularyStore, IVocabularyDashboardQueries
{
    public async Task<VocabularyDashboardActivityDto> GetDashboardActivityAsync(
        Guid userId, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool hasDue = await DueReviews(userId, today, now).AnyAsync(cancellationToken);
        bool hasCards = hasDue || await context.VocabCards.AsNoTracking()
            .AnyAsync(card => card.UserId == userId && card.CreatedAt <= now, cancellationToken);
        return new(hasCards, hasDue);
    }

    public async Task<bool> LockOwnerAsync(Guid userId, CancellationToken cancellationToken)
    {
        // All vocabulary writes for an owner share a transaction lock: duplicate saves and
        // retries using the same key cannot race, even when they target different reviews.
        List<Guid> users = await context.Database.SqlQuery<Guid>(
            $"SELECT id FROM identity.users WHERE id = {userId} AND is_active FOR NO KEY UPDATE")
            .ToListAsync(cancellationToken);
        return users.Count == 1;
    }

    public Task<OwnedVocabularyCard?> FindCardAsync(Guid userId, string word, CancellationToken cancellationToken) =>
        (from card in context.VocabCards
         join review in context.ReviewItems on new { card.UserId, Id = (Guid?)card.Id }
             equals new { review.UserId, Id = review.VocabCardId }
         where card.UserId == userId && card.Word == word && review.ItemType == ReviewItemType.Vocab
         select new OwnedVocabularyCard(card, review)).SingleOrDefaultAsync(cancellationToken);

    public async Task<ApprovedVocabularySource?> GetApprovedSourceAsync(Guid userId, Guid pairId, CancellationToken cancellationToken)
    {
        // Hold approval stable until the card and its schedule commit. The ownership check
        // below prevents source IDs from exposing explanations before the learner submits.
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM vocabulary.paraphrase_pairs WHERE id = {pairId} FOR SHARE", cancellationToken);
        return await (
            from pair in context.ParaphrasePairs.AsNoTracking()
            join question in context.Questions.AsNoTracking() on pair.QuestionId equals question.Id
            join passage in context.Passages.AsNoTracking() on question.PassageId equals passage.Id
            where pair.Id == pairId && pair.Status == ParaphrasePairStatus.Approved
                && question.Status == QuestionStatus.Published
                && context.Attempts.Any(attempt => attempt.UserId == userId && attempt.PassageId == passage.Id
                    && attempt.Status == AttemptStatus.Submitted)
            select new ApprovedVocabularySource(question.Id, pair.SourceSentence, pair.EquivalentSentence, passage.Body))
            .SingleOrDefaultAsync(cancellationToken);
    }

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
            review.Id, card.Id, card.Word, card.ContextSentence, review.DueDate, review.LeitnerBox, card.Paraphrase);

    public async Task<VocabularyDashboardReviewsDto> GetReviewsAsync(Guid userId, DateOnly localToday,
        DateTimeOffset weekStartUtc, DateTimeOffset cutoffUtc, int previewLimit, CancellationToken cancellationToken)
    {
        // Count and preview must observe the same database snapshot during concurrent reviews.
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        IQueryable<DueVocabularyReviewDto> due = DueReviews(userId, localToday, cutoffUtc);
        int dueCount = await due.CountAsync(cancellationToken);
        List<VocabularyDashboardReviewItemDto> preview = await due.Take(Math.Clamp(previewLimit, 0, 4))
            .Select(item => new VocabularyDashboardReviewItemDto(item.Id, item.Word, item.Paraphrase, item.DueDate))
            .ToListAsync(cancellationToken);
        int reviewed = await context.ReviewEvents.AsNoTracking().CountAsync(completion => completion.UserId == userId
            && completion.ReviewedAtUtc >= weekStartUtc && completion.ReviewedAtUtc <= cutoffUtc, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(dueCount, reviewed, preview);
    }

    public Task<ReviewEvent?> FindReviewEventAsync(Guid userId, string key, CancellationToken cancellationToken) =>
        context.ReviewEvents.AsNoTracking().SingleOrDefaultAsync(completion => completion.UserId == userId
            && completion.IdempotencyKey == key, cancellationToken);

    public void AddReviewEvent(ReviewEvent reviewEvent) => context.ReviewEvents.Add(reviewEvent);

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

    public Task<PagedResult<VocabularyCardDto>> ListCardsAsync(Guid userId, DateTimeOffset now,
    PageRequest page, CancellationToken cancellationToken) =>
    EfStoreOperations.ReadPageAsync(
        from card in context.VocabCards.AsNoTracking()
        join review in context.ReviewItems.AsNoTracking()
            on new { card.UserId, Id = (Guid?)card.Id }
            equals new { review.UserId, Id = review.VocabCardId }
        where card.UserId == userId
            && review.ItemType == ReviewItemType.Vocab
            && card.CreatedAt <= now
        orderby card.CreatedAt descending, card.Id
        select new VocabularyCardDto(
            card.Id,
            review.Id,
            card.Word,
            card.ContextSentence,
            card.Paraphrase,
            card.CreatedAt,
            review.DueDate,
            review.LeitnerBox,
            review.StreakCorrect),
        page,
        cancellationToken);
}
