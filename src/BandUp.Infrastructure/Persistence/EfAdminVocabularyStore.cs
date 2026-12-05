using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.Admin;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfAdminVocabularyStore(BandUpDbContext context) : IAdminVocabularyStore
{
    public void Add(VocabularyWord word) => context.VocabularyWords.Add(word);
    public void Remove(VocabularyWord word) => context.VocabularyWords.Remove(word);

    public async Task<VocabularyWord?> LoadForUpdateAsync(Guid id, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM vocabulary.words WHERE id = {id} FOR UPDATE", cancellationToken);
        return await context.VocabularyWords.SingleOrDefaultAsync(word => word.Id == id, cancellationToken);
    }

    public async Task<bool> IsReferencedAsync(Guid id, CancellationToken cancellationToken) =>
        await context.QuestionVocabulary.AnyAsync(link => link.VocabularyId == id, cancellationToken)
        || await context.VocabCards.AnyAsync(card => card.VocabularyId == id, cancellationToken);

    public Task<AdminVocabularyDto?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        Project(context.VocabularyWords.AsNoTracking().Where(word => word.Id == id))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<PagedResult<AdminVocabularyDto>> ListAsync(PageRequest page, string? search, bool includeInactive,
        CancellationToken cancellationToken)
    {
        IQueryable<VocabularyWord> words = context.VocabularyWords.AsNoTracking();
        if (!includeInactive)
        {
            words = words.Where(word => word.IsActive);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            string term = search.Trim().ToLowerInvariant();
            words = words.Where(word => word.Word.ToLower().Contains(term));
        }
        return EfStoreOperations.ReadPageAsync(Project(words.OrderBy(word => word.Word).ThenBy(word => word.Id)),
            page, cancellationToken);
    }

    public async Task<bool> CanMapAsync(IReadOnlyCollection<Guid> requested, IReadOnlyCollection<Guid> retained,
        CancellationToken cancellationToken)
    {
        if (requested.Count == 0)
        {
            return true;
        }
        Guid[] ids = requested.Order().ToArray();
        // Stable row-lock ordering avoids deadlocks when different questions share several words.
        List<VocabularyWord> words = await context.VocabularyWords.FromSqlInterpolated(
            $"SELECT * FROM vocabulary.words WHERE id = ANY({ids}) ORDER BY id FOR SHARE")
            .AsNoTracking().ToListAsync(cancellationToken);
        return words.Count == ids.Length && words.All(word => word.IsActive || retained.Contains(word.Id));
    }

    private static IQueryable<AdminVocabularyDto> Project(IQueryable<VocabularyWord> words) =>
        words.Select(word => new AdminVocabularyDto(word.Id, word.Word, word.Paraphrase, word.ContextSentence,
            word.IsActive, word.CreatedAt, word.UpdatedAt));
}
