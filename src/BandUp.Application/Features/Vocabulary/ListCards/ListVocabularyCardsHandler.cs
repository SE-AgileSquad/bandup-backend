using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Vocabulary.ListCards;

public sealed class ListVocabularyCardsHandler(
    IVocabularyStore store,
    ICurrentUser currentUser,
    TimeProvider clock)
    : IQueryHandler<ListVocabularyCardsQuery, PagedResult<VocabularyCardDto>>
{
    public async Task<Result<PagedResult<VocabularyCardDto>>> HandleAsync(
        ListVocabularyCardsQuery query,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<PagedResult<VocabularyCardDto>>.Failure(
                Error.Unauthorized("An authenticated user is required."));
        }

        DateTimeOffset now = clock.GetUtcNow();

        return Result<PagedResult<VocabularyCardDto>>.Success(
            await store.ListCardsAsync(
                userId,
                now,
                query.Page,
                cancellationToken));
    }
}
