using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;
namespace BandUp.Application.Features.Vocabulary.SaveVocabCard;
public sealed class SaveVocabCardHandler(IVocabularyStore store, IUserVocabularyStore catalog,
    ICurrentUser currentUser, TimeProvider clock) : ICommandHandler<SaveVocabCardCommand, SavedVocabCardDto>
{
    public async Task<Result<SavedVocabCardDto>> HandleAsync(SaveVocabCardCommand command, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<SavedVocabCardDto>.Failure(Error.Unauthorized("An authenticated user is required."));
        }
        var zone = LearnerTimeZone.Resolve(command.TimeZone);
        if (zone.IsFailure)
        {
            return Result<SavedVocabCardDto>.Failure(zone.Error!);
        }
        if (!await store.LockOwnerAsync(userId, ct))
        {
            return Result<SavedVocabCardDto>.Failure(Error.Forbidden("An active account is required."));
        }
        VocabularyWord? word = await catalog.LockWordAsync(command.VocabularyId, ct);
        if (word is null || command.SourceQuestionId is { } source
            && !await catalog.CanSaveFromQuestionAsync(userId, source, word.Id, ct))
        {
            return Result<SavedVocabCardDto>.Failure(Error.NotFound("Vocabulary source not found."));
        }
        VocabCard? card = await catalog.FindSavedAsync(userId, word.Id, ct);
        if (card is null)
        {
            if (!word.IsActive)
            {
                return Result<SavedVocabCardDto>.Failure(Error.NotFound("Active vocabulary word not found."));
            }
            card = VocabCard.Save(userId, word, clock.GetUtcNow(), command.SourceQuestionId);
            store.AddCard(card);
        }
        var review = await catalog.FindScheduleAsync(userId, card.Id, ct);
        if (review is null)
        {
            review = ReviewItem.ScheduleVocabulary(card, LearnerTimeZone.DateAt(clock.GetUtcNow(), zone.Value));
            store.AddReview(review);
        }
        return Result<SavedVocabCardDto>.Success(new(card.Id, review.Id, review.DueDate) { VocabularyId = word.Id });
    }
}
