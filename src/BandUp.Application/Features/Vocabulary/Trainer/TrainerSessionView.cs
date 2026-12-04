using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary.Trainer;

internal static class TrainerSessionView
{
    public static async Task<TrainerSessionDto> ReadAsync(
        IParaphraseTrainerStore store, ParaphraseTrainerSession session, TimeProvider clock, CancellationToken ct)
    {
        IReadOnlyDictionary<Guid, TrainerContent> content = await store.ReadContentAsync(
            session.UserId, [.. session.Exercises.Select(exercise => exercise.ParaphrasePairId)], ct);
        return From(session, content, clock.GetUtcNow());
    }

    public static TrainerSessionDto From(
        ParaphraseTrainerSession session, IReadOnlyDictionary<Guid, TrainerContent> content, DateTimeOffset now)
    {
        DateOnly today = ParaphraseReviewCalendar.DateAt(now);
        bool expired = session.IsExpired(now);
        TrainerExerciseDto[] exercises = [.. session.Exercises.OrderBy(exercise => exercise.Position).Select(exercise =>
        {
            TrainerContent item = content[exercise.ParaphrasePairId];
            if (exercise.AnsweredAt.HasValue)
            {
                return new TrainerExerciseDto(exercise.Id, TrainerExerciseStatus.Answered, item.Pair.SourceSentence,
                    Options(exercise, item.Pair), Answer(exercise, item.Pair));
            }

            if (!item.Eligible || (session.LessonId.HasValue && item.Pair.LessonId != session.LessonId)
                || (session.Mode == ParaphraseTrainerMode.DueReviews &&
                !exercise.MatchesScheduledReview(item.ReviewDueDate, today)))
            {
                return new TrainerExerciseDto(exercise.Id, TrainerExerciseStatus.Unavailable, null, [], null);
            }

            return expired
                ? new TrainerExerciseDto(exercise.Id, TrainerExerciseStatus.Expired, null, [], null)
                : new TrainerExerciseDto(exercise.Id, TrainerExerciseStatus.Pending, item.Pair.SourceSentence,
                    Options(exercise, item.Pair), null);
        })];

        int available = exercises.Count(item => item.Status == TrainerExerciseStatus.Pending);
        TrainerSessionStatus status = available > 0 ? TrainerSessionStatus.Active
            : exercises.Any(item => item.Status == TrainerExerciseStatus.Expired)
                ? TrainerSessionStatus.Expired : TrainerSessionStatus.Completed;
        var progress = new TrainerProgressDto(exercises.Length, exercises.Count(item => item.Answer is not null),
            exercises.Count(item => item.Answer?.IsCorrect == true), available,
            exercises.Count(item => item.Status == TrainerExerciseStatus.Unavailable));
        return new(session.Id, session.Mode, session.AttemptId, session.TimeZone, session.CreatedAt,
            session.ExpiresAt, status, exercises, progress) { LessonId = session.LessonId };
    }

    public static TrainerAnswerDto Answer(ParaphraseTrainerExercise exercise, ParaphrasePair pair) =>
        new(exercise.Id, exercise.SelectedOptionId!.Value, exercise.CorrectOptionId,
            exercise.SelectedOptionId == exercise.CorrectOptionId, pair.ExerciseExplanation!, exercise.AnsweredAt!.Value,
            new(exercise.NextDueDate.HasValue, exercise.NextDueDate, exercise.LeitnerBoxAfter, exercise.StreakCorrectAfter));

    private static IReadOnlyList<TrainerOptionDto> Options(ParaphraseTrainerExercise exercise, ParaphrasePair pair)
    {
        TrainerOptionDto[] options =
        [
            new(exercise.CorrectOptionId, pair.EquivalentSentence),
            new(exercise.FirstDistractorId, pair.DistractorOne!),
            new(exercise.SecondDistractorId, pair.DistractorTwo!),
        ];
        // The three independent random IDs also give a stable, uniformly shuffled display order.
        return options.OrderBy(option => option.Id).ToArray();
    }
}
