using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;
namespace BandUp.Application.Features.Vocabulary;
public sealed record CatalogVocabularyDto(Guid Id, string Word, string Paraphrase, string ContextSentence,
    bool IsActive, bool IsSaved, Guid? CardId);
public sealed record VocabularyLevelDto(int Level, int IntervalDays, int CardCount);
public sealed record VocabularySummaryDto(int TotalCards, int DueCount, DateOnly? NextReviewDate,
    int ReviewedToday, int RememberedToday, int MissedToday, IReadOnlyList<VocabularyLevelDto> Levels);
public interface IUserVocabularyStore
{
    Task<VocabularyWord?> LockWordAsync(Guid id, CancellationToken ct);
    Task<VocabCard?> FindSavedAsync(Guid userId, Guid vocabularyId, CancellationToken ct);
    Task<ReviewItem?> FindScheduleAsync(Guid userId, Guid cardId, CancellationToken ct);
    Task<bool> CanSaveFromQuestionAsync(Guid userId, Guid questionId, Guid vocabularyId, CancellationToken ct);
    Task<PagedResult<CatalogVocabularyDto>> ListCatalogAsync(Guid userId, PageRequest page, string? search, CancellationToken ct);
    Task<VocabularySummaryDto> GetSummaryAsync(Guid userId, DateOnly today, DateTimeOffset dayStart,
        DateTimeOffset now, CancellationToken ct);
}
public sealed record ListVocabularyCatalogQuery(PageRequest Page, string? Search = null) : IQuery<PagedResult<CatalogVocabularyDto>>;
public sealed record GetVocabularySummaryQuery(string? TimeZone = null) : IQuery<VocabularySummaryDto>;
public sealed class ListVocabularyCatalogHandler(IUserVocabularyStore store, ICurrentUser currentUser)
    : IQueryHandler<ListVocabularyCatalogQuery, PagedResult<CatalogVocabularyDto>>
{
    public async Task<Result<PagedResult<CatalogVocabularyDto>>> HandleAsync(ListVocabularyCatalogQuery query, CancellationToken ct)
    {
        if (currentUser.UserId is not { } id || id == Guid.Empty)
        {
            return Result<PagedResult<CatalogVocabularyDto>>.Failure(Error.Unauthorized("Sign in to access vocabulary."));
        }
        return Result<PagedResult<CatalogVocabularyDto>>.Success(await store.ListCatalogAsync(id, query.Page, query.Search, ct));
    }
}
public sealed class GetVocabularySummaryHandler(IUserVocabularyStore store, ICurrentUser currentUser, TimeProvider clock)
    : IQueryHandler<GetVocabularySummaryQuery, VocabularySummaryDto>
{
    public async Task<Result<VocabularySummaryDto>> HandleAsync(GetVocabularySummaryQuery query, CancellationToken ct)
    {
        if (currentUser.UserId is not { } id || id == Guid.Empty)
        {
            return Result<VocabularySummaryDto>.Failure(Error.Unauthorized("Sign in to access vocabulary."));
        }
        var now = clock.GetUtcNow();
        var calendar = BandUp.Application.Features.Dashboard.User.DashboardCalendar.Create(query.TimeZone, now);
        if (calendar.IsFailure)
        {
            return Result<VocabularySummaryDto>.Failure(calendar.Error!);
        }
        DateOnly today = calendar.Value.Context.Today;
        return Result<VocabularySummaryDto>.Success(await store.GetSummaryAsync(id, today,
            calendar.Value.UtcDayStart(today), now, ct));
    }
}
