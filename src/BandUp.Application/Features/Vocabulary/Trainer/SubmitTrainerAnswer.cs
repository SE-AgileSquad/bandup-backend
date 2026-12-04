using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;
using FluentValidation;

namespace BandUp.Application.Features.Vocabulary.Trainer;

public sealed record SubmitTrainerAnswerCommand(Guid SessionId, Guid ExerciseId, Guid OptionId, string IdempotencyKey)
    : ICommand<SubmitTrainerAnswerDto>;

public sealed class SubmitTrainerAnswerValidator : AbstractValidator<SubmitTrainerAnswerCommand>
{
    public SubmitTrainerAnswerValidator()
    {
        RuleFor(command => command.ExerciseId).NotEmpty().OverridePropertyName("exerciseId");
        RuleFor(command => command.OptionId).NotEmpty().OverridePropertyName("optionId");
        RuleFor(command => command.IdempotencyKey).NotEmpty()
            .MaximumLength(ParaphraseTrainerExercise.MaxIdempotencyKeyLength).OverridePropertyName("Idempotency-Key");
    }
}

public sealed class SubmitTrainerAnswerHandler(
    ICurrentUser currentUser, IParaphraseTrainerStore store, IUnitOfWork unitOfWork, TimeProvider clock)
    : ICommandHandler<SubmitTrainerAnswerCommand, SubmitTrainerAnswerDto>
{
    public async Task<Result<SubmitTrainerAnswerDto>> HandleAsync(SubmitTrainerAnswerCommand command, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } owner || owner == Guid.Empty)
        {
            return Result<SubmitTrainerAnswerDto>.Failure(TrainerErrors.Unauthorized());
        }

        ParaphraseTrainerSession? session = await store.LockSessionAsync(owner, command.SessionId, ct);
        ParaphraseTrainerExercise? exercise = session?.Exercises.SingleOrDefault(item => item.Id == command.ExerciseId);
        if (session is null || exercise is null)
        {
            return Result<SubmitTrainerAnswerDto>.Failure(TrainerErrors.SessionNotFound());
        }

        if (exercise.AnsweredAt.HasValue)
        {
            return exercise.IdempotencyKey == command.IdempotencyKey && exercise.SelectedOptionId == command.OptionId
                ? await ResultAsync(session, exercise.Id, ct)
                : Result<SubmitTrainerAnswerDto>.Failure(TrainerErrors.Conflict());
        }

        if (session.Exercises.Any(item => item.IdempotencyKey == command.IdempotencyKey))
        {
            return Result<SubmitTrainerAnswerDto>.Failure(TrainerErrors.Conflict());
        }

        if (session.IsExpired(clock.GetUtcNow()))
        {
            return Result<SubmitTrainerAnswerDto>.Failure(TrainerErrors.Expired());
        }

        if (!exercise.HasOption(command.OptionId))
        {
            return Result<SubmitTrainerAnswerDto>.Failure(Error.Validation(
                new Dictionary<string, string[]> { ["optionId"] = ["Select an option from this exercise."] }));
        }

        ParaphrasePair? pair = await store.LockEligiblePairAsync(exercise.ParaphrasePairId, ct);
        if (pair is null || (session.LessonId.HasValue && pair.LessonId != session.LessonId))
        {
            return Result<SubmitTrainerAnswerDto>.Failure(TrainerErrors.Stale());
        }

        ReviewItem? review = exercise.InitialReview || exercise.ExpectedDueDate.HasValue
            ? await store.LockReviewAsync(owner, pair.Id, ct) : null;
        DateTimeOffset now = ParaphraseTrainerSession.DatabaseTime(clock.GetUtcNow());
        if (session.IsExpired(now))
        {
            return Result<SubmitTrainerAnswerDto>.Failure(TrainerErrors.Expired());
        }

        DateOnly today = ParaphraseReviewCalendar.DateAt(now);
        ReviewItem? applied = null;
        if (session.Mode == ParaphraseTrainerMode.DueReviews)
        {
            if (review is null || !exercise.MatchesScheduledReview(review.DueDate, today))
            {
                return Result<SubmitTrainerAnswerDto>.Failure(TrainerErrors.Stale());
            }

            applied = review;
        }
        else if (exercise.InitialReview && review is null)
        {
            applied = ReviewItem.ScheduleParaphrase(owner, pair, today);
            store.AddReview(applied);
        }

        if (applied is not null)
        {
            bool isCorrect = exercise.CorrectOptionId == command.OptionId;
            applied.RecordReview(isCorrect, now);
            // The session exercise owns Trainer idempotency; Vocabulary keys are owner-scoped.
            store.AddReviewEvent(ReviewEvent.Create(applied, isCorrect, TimeZoneInfo.Utc.Id, null));
        }
        exercise.RecordAnswer(command.OptionId, command.IdempotencyKey, now, applied);
        // Flush both changes in the dispatcher transaction before reading the updated state.
        await unitOfWork.SaveChangesAsync(ct);
        return await ResultAsync(session, exercise.Id, ct);
    }

    private async Task<Result<SubmitTrainerAnswerDto>> ResultAsync(
        ParaphraseTrainerSession session, Guid exerciseId, CancellationToken ct)
    {
        TrainerSessionDto view = await TrainerSessionView.ReadAsync(store, session, clock, ct);
        TrainerAnswerDto answer = view.Exercises.Single(item => item.Id == exerciseId).Answer!;
        return Result<SubmitTrainerAnswerDto>.Success(new(answer, view.Status, view.Progress));
    }
}
