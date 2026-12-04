using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary.Admin;

public sealed record VocabularyInput(string Word, string Paraphrase, string ContextSentence);
public sealed record AdminVocabularyDto(Guid Id, string Word, string Paraphrase, string ContextSentence,
    bool IsActive, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public interface IAdminVocabularyStore
{
    void Add(VocabularyWord word);
    void Remove(VocabularyWord word);
    Task<VocabularyWord?> LoadForUpdateAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> IsReferencedAsync(Guid id, CancellationToken cancellationToken);
    Task<AdminVocabularyDto?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<PagedResult<AdminVocabularyDto>> ListAsync(PageRequest page, string? search, bool includeInactive,
        CancellationToken cancellationToken);
    // Locks the selected words until the question write commits, serializing against deletion.
    Task<bool> CanMapAsync(IReadOnlyCollection<Guid> requested, IReadOnlyCollection<Guid> retained,
        CancellationToken cancellationToken);
}
