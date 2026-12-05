using System.Data;
using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary;
using BandUp.Domain.Exams;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
namespace BandUp.Infrastructure.Persistence;
public sealed class EfUserVocabularyStore(BandUpDbContext context) : IUserVocabularyStore
{
    public async Task<VocabularyWord?> LockWordAsync(Guid id, CancellationToken ct)
    {
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM vocabulary.words WHERE id = {id} FOR SHARE", ct);
        return await context.VocabularyWords.AsNoTracking().SingleOrDefaultAsync(word => word.Id == id, ct);
    }
    public Task<VocabCard?> FindSavedAsync(Guid userId, Guid vocabularyId, CancellationToken ct) =>
        context.VocabCards.SingleOrDefaultAsync(card => card.UserId == userId && card.VocabularyId == vocabularyId, ct);
    public Task<ReviewItem?> FindScheduleAsync(Guid userId, Guid cardId, CancellationToken ct) =>
        context.ReviewItems.SingleOrDefaultAsync(review => review.UserId == userId && review.VocabCardId == cardId, ct);
    public Task<bool> CanSaveFromQuestionAsync(Guid userId, Guid questionId, Guid vocabularyId, CancellationToken ct) =>
        (from link in context.QuestionVocabulary
         join question in context.Questions on link.QuestionId equals question.Id
         where link.QuestionId == questionId && link.VocabularyId == vocabularyId
             && context.Attempts.Any(attempt => attempt.UserId == userId && attempt.PassageId == question.PassageId
                 && attempt.Status == AttemptStatus.Submitted)
         select link).AnyAsync(ct);
    public Task<PagedResult<CatalogVocabularyDto>> ListCatalogAsync(Guid userId, PageRequest page, string? search, CancellationToken ct)
    {
        var words = context.VocabularyWords.AsNoTracking().Where(word => word.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            words = words.Where(word => word.Word.ToLower().Contains(term));
        }
        return EfStoreOperations.ReadPageAsync(words.OrderBy(word => word.Word).ThenBy(word => word.Id)
            .Select(word => new CatalogVocabularyDto(word.Id, word.Word, word.Paraphrase, word.ContextSentence, word.IsActive,
                context.VocabCards.Any(card => card.UserId == userId && card.VocabularyId == word.Id),
                context.VocabCards.Where(card => card.UserId == userId && card.VocabularyId == word.Id)
                    .Select(card => (Guid?)card.Id).SingleOrDefault())), page, ct);
    }
    public async Task<VocabularySummaryDto> GetSummaryAsync(Guid userId, DateOnly today, DateTimeOffset dayStart,
        DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var cards = context.VocabCards.AsNoTracking().Where(card => card.UserId == userId && card.CreatedAt <= now);
        var reviews = context.ReviewItems.AsNoTracking().Where(item => item.UserId == userId && item.ItemType == ReviewItemType.Vocab
            && cards.Any(card => card.Id == item.VocabCardId));
        int total = await cards.CountAsync(ct);
        int due = await reviews.CountAsync(item => item.DueDate <= today, ct);
        DateOnly? next = await reviews.Select(item => (DateOnly?)item.DueDate).MinAsync(ct);
        var counts = await reviews.GroupBy(item => item.LeitnerBox).Select(group => new { Box = group.Key, Count = group.Count() }).ToListAsync(ct);
        var events = context.ReviewEvents.AsNoTracking().Where(item => item.UserId == userId && item.ItemType == ReviewItemType.Vocab && item.ReviewedAtUtc >= dayStart && item.ReviewedAtUtc <= now);
        int reviewed = await events.CountAsync(ct);
        int remembered = await events.CountAsync(item => item.IsCorrect, ct);
        int[] intervals = [1, 2, 4, 8, 16];
        var levels = Enumerable.Range(1, 5).Select(level => new VocabularyLevelDto(level, intervals[level - 1],
            counts.SingleOrDefault(item => item.Box == level)?.Count ?? 0)).ToArray();
        await tx.CommitAsync(ct);
        return new(total, due, next, reviewed, remembered, reviewed - remembered, levels);
    }
}
