using System.Data;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Vocabulary.ListDueReviews;
using BandUp.Application.Features.Vocabulary.Trainer;
using BandUp.Domain.Content;
using BandUp.Domain.Vocabulary;
using BandUp.Domain.Exams;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfVocabularyStore(BandUpDbContext context) : IVocabularyStore, IVocabularyDashboardQueries
{
    public bool HasReviewHistory => true;

    public Task<int> CountDueParaphrasesAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        ParaphraseExerciseContent.DueReviews(context, userId, ParaphraseReviewCalendar.DateAt(now))
            .CountAsync(cancellationToken);

    public async Task<VocabularyDashboardActivityDto> GetDashboardActivityAsync(
        Guid userId, DateOnly today, DateTimeOffset now, CancellationToken cancellationToken)
    {
        bool hasDue = await DueReviews(userId, today, now).AnyAsync(cancellationToken);
        bool hasCards = hasDue || await context.VocabCards.AsNoTracking()
            .AnyAsync(card => card.UserId == userId && card.CreatedAt <= now, cancellationToken);
        bool hasActivity = hasCards || await context.ReviewEvents.AsNoTracking()
            .AnyAsync(completion => completion.UserId == userId && completion.ReviewedAtUtc <= now, cancellationToken);
        return new(hasActivity, hasDue);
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
         join review in context.ReviewItems.Where(item => item.ItemType == ReviewItemType.Vocab)
             on new { card.UserId, Id = (Guid?)card.Id }
             equals new { review.UserId, Id = review.VocabCardId } into reviews
         from review in reviews.DefaultIfEmpty()
         where card.UserId == userId && card.Word == word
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

    public void AddCard(VocabCard card) => context.VocabCards.Add(card);

    public void AddReview(ReviewItem review) => context.ReviewItems.Add(review);

    public async Task<PagedResult<VocabCardDto>> ListCardsAsync(
        Guid userId, PageRequest page, CancellationToken cancellationToken)
    {
        await using var snapshot = await context.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        var result = await EfStoreOperations.ReadPageAsync(context.VocabCards.AsNoTracking()
            .Where(card => card.UserId == userId)
            .OrderByDescending(card => card.CreatedAt).ThenByDescending(card => card.Id)
            .Select(card => new VocabCardDto(card.Id, card.Word, card.ContextSentence, card.SourceQuestionId,
                card.Meaning, card.CreatedAt, card.Paraphrase)), page, cancellationToken);
        await snapshot.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<bool> DeleteCardAsync(Guid userId, Guid cardId, CancellationToken cancellationToken) =>
        // Serialize with saves and completions. The cascade removes the schedule and detaches its history.
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            WITH locked_owner AS MATERIALIZED (
                SELECT id FROM identity.users WHERE id = {userId} AND is_active FOR NO KEY UPDATE
            )
            DELETE FROM vocabulary.vocab_cards AS card
            USING locked_owner
            WHERE card.user_id = locked_owner.id AND card.id = {cardId}
            """, cancellationToken) == 1;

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
        int dueParaphrases = await CountDueParaphrasesAsync(userId, cutoffUtc, cancellationToken);
        List<VocabularyDashboardReviewItemDto> preview = await due.Take(Math.Clamp(previewLimit, 0, 4))
            .Select(item => new VocabularyDashboardReviewItemDto(item.Id, item.Word, item.Paraphrase, item.DueDate))
            .ToListAsync(cancellationToken);
        int reviewed = await context.ReviewEvents.AsNoTracking().CountAsync(completion => completion.UserId == userId
            && completion.ReviewedAtUtc >= weekStartUtc && completion.ReviewedAtUtc <= cutoffUtc, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(dueCount, reviewed, preview) { DueParaphraseCount = dueParaphrases };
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
}
