using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Vocabulary;

public sealed record VocabCardDto(Guid Id, string Word, string ContextSentence, Guid? SourceQuestionId,
    string? Meaning, DateTimeOffset CreatedAt, string? Paraphrase = null)
{
    public Guid? VocabularyId { get; init; }
    public Guid? ReviewId { get; init; }
    public DateOnly? DueDate { get; init; }
    public int? LeitnerBox { get; init; }
    public int? StreakCorrect { get; init; }
}

public sealed record ListVocabCardsQuery(PageRequest Page) : IQuery<PagedResult<VocabCardDto>>;

public sealed class ListVocabCardsHandler(IVocabularyStore store, ICurrentUser currentUser)
    : IQueryHandler<ListVocabCardsQuery, PagedResult<VocabCardDto>>
{
    public async Task<Result<PagedResult<VocabCardDto>>> HandleAsync(
        ListVocabCardsQuery query, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<PagedResult<VocabCardDto>>.Failure(Error.Unauthorized("An authenticated user is required."));
        }

        return Result<PagedResult<VocabCardDto>>.Success(
            await store.ListCardsAsync(userId, query.Page, cancellationToken));
    }
}

public sealed record DeleteVocabCardCommand(Guid CardId) : ICommand<bool>;

public sealed class DeleteVocabCardHandler(IVocabularyStore store, ICurrentUser currentUser)
    : ICommandHandler<DeleteVocabCardCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteVocabCardCommand command, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<bool>.Failure(Error.Unauthorized("An authenticated user is required."));
        }

        return await store.DeleteCardAsync(userId, command.CardId, cancellationToken)
            ? Result<bool>.Success(true)
            : Result<bool>.Failure(Error.NotFound("Vocabulary card not found."));
    }
}
