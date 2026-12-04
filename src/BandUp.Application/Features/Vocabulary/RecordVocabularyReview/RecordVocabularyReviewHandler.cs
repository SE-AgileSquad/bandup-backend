using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary.RecordVocabularyReview;

public sealed class RecordVocabularyReviewHandler(IVocabularyStore store, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<RecordVocabularyReviewCommand, VocabularyReviewDto>
{
    public async Task<Result<VocabularyReviewDto>> HandleAsync(
        RecordVocabularyReviewCommand command, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<VocabularyReviewDto>.Failure(Error.Unauthorized("An authenticated user is required."));
        }

        Result<TimeZoneInfo> zone = LearnerTimeZone.Resolve(command.TimeZone);
        if (zone.IsFailure)
        {
            return Result<VocabularyReviewDto>.Failure(zone.Error!);
        }

        if (!await store.LockOwnerAsync(userId, cancellationToken))
        {
            return Result<VocabularyReviewDto>.Failure(Error.Forbidden("An active account is required."));
        }
        if (command.IdempotencyKey is { } key
            && await store.FindReviewEventAsync(userId, key, cancellationToken) is { } previous)
        {
            return previous.ReviewItemId == command.ReviewId && previous.IsCorrect == command.IsCorrect
                && previous.TimeZoneId == zone.Value.Id
                ? Result<VocabularyReviewDto>.Success(Response(previous))
                : Result<VocabularyReviewDto>.Failure(Error.Conflict("This Idempotency-Key was already used for a different review request."));
        }
        ReviewItem? review = await store.LoadReviewForUpdateAsync(userId, command.ReviewId, cancellationToken);
        if (review is null)
        {
            return Result<VocabularyReviewDto>.Failure(Error.NotFound("Vocabulary review not found."));
        }

        DateTimeOffset now = clock.GetUtcNow();
        // PostgreSQL persists microseconds; the first response and every replay use identical timestamps.
        now = now.AddTicks(-(now.Ticks % 10));
        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(now, zone.Value);
        if (!review.IsDue(DateOnly.FromDateTime(localNow.DateTime)))
        {
            return Result<VocabularyReviewDto>.Failure(Error.Conflict("This review is not due yet."));
        }

        review.RecordReview(command.IsCorrect!.Value, localNow);
        ReviewEvent completion = ReviewEvent.Create(review, command.IsCorrect.Value, zone.Value.Id, command.IdempotencyKey);
        store.AddReviewEvent(completion);
        return Result<VocabularyReviewDto>.Success(Response(completion));
    }

    private static VocabularyReviewDto Response(ReviewEvent completion) => new(
        completion.ReviewItemId, completion.LeitnerBox, completion.DueDate, completion.StreakCorrect, completion.ReviewedAtUtc);
}
