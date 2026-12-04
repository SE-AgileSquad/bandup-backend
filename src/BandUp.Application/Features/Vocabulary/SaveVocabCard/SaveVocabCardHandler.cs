using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary.SaveVocabCard;

public sealed class SaveVocabCardHandler(IVocabularyStore store, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<SaveVocabCardCommand, SavedVocabCardDto>
{
    public async Task<Result<SavedVocabCardDto>> HandleAsync(
        SaveVocabCardCommand command, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<SavedVocabCardDto>.Failure(Error.Unauthorized("An authenticated user is required."));
        }

        Result<TimeZoneInfo> zone = LearnerTimeZone.Resolve(command.TimeZone);
        if (zone.IsFailure)
        {
            return Result<SavedVocabCardDto>.Failure(zone.Error!);
        }

        if (!await store.LockOwnerAsync(userId, cancellationToken))
        {
            return Result<SavedVocabCardDto>.Failure(Error.Forbidden("An active account is required."));
        }

        ApprovedVocabularySource? source = null;
        if (command.SourceParaphrasePairId is { } pairId)
        {
            source = await store.GetApprovedSourceAsync(userId, pairId, cancellationToken);
            if (source is null || command.SourceQuestionId is { } suppliedQuestion && suppliedQuestion != source.QuestionId)
            {
                return Result<SavedVocabCardDto>.Failure(Error.NotFound("Approved reading source not found in your submitted results."));
            }
        }
        if (source is null && command.SourceQuestionId is { } questionId
            && !await store.PublishedQuestionExistsAsync(questionId, cancellationToken))
        {
            return Result<SavedVocabCardDto>.Failure(Error.NotFound("Published source question not found."));
        }

        DateTimeOffset now = clock.GetUtcNow();
        string word = (source?.Word ?? command.Word!).Trim();
        string? paraphrase = source?.Paraphrase ?? command.Paraphrase;
        OwnedVocabularyCard? existing = await store.FindCardAsync(userId, word, cancellationToken);
        if (existing is not null)
        {
            existing.Card.EnrichParaphrase(paraphrase);
            return Result<SavedVocabCardDto>.Success(new(existing.Card.Id, existing.Review.Id, existing.Review.DueDate));
        }

        VocabCard card = VocabCard.Create(userId, word, source?.ContextSentence ?? command.ContextSentence!, now,
            source?.QuestionId ?? command.SourceQuestionId, paraphrase);
        ReviewItem review = ReviewItem.ScheduleVocabulary(card, LearnerTimeZone.DateAt(now, zone.Value));
        store.Add(card, review);
        return Result<SavedVocabCardDto>.Success(new SavedVocabCardDto(card.Id, review.Id, review.DueDate));
    }
}
