using System.Text.Json.Serialization;
using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary.Trainer;

public enum TrainerSessionStatus { Empty, Active, Completed, Expired }
public enum TrainerExerciseStatus { Pending, Answered, Unavailable, Expired }

public sealed record TrainerOptionDto(Guid Id, string Text);
public sealed record TrainerScheduleDto(bool Applied, DateOnly? DueDate, int? LeitnerBox, int? StreakCorrect);
public sealed record TrainerAnswerDto(
    Guid ExerciseId, Guid SelectedOptionId, Guid CorrectOptionId, bool IsCorrect, string Explanation,
    DateTimeOffset AnsweredAt, TrainerScheduleDto Scheduling);
public sealed record TrainerExerciseDto(
    Guid Id, TrainerExerciseStatus Status, string? SourceSentence, IReadOnlyList<TrainerOptionDto> Options,
    TrainerAnswerDto? Answer);
public sealed record TrainerProgressDto(int Total, int Answered, int Correct, int Available, int Unavailable);
public sealed record TrainerSessionDto(
    Guid? Id, ParaphraseTrainerMode Mode, Guid? AttemptId, string TimeZone, DateTimeOffset? CreatedAt,
    DateTimeOffset? ExpiresAt, TrainerSessionStatus Status, IReadOnlyList<TrainerExerciseDto> Exercises,
    TrainerProgressDto Progress)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? LessonId { get; init; }
}
public sealed record SubmitTrainerAnswerDto(TrainerAnswerDto Answer, TrainerSessionStatus Status, TrainerProgressDto Progress);

internal static class TrainerErrors
{
    public static Error Unauthorized() => Error.Unauthorized("Sign in to use Paraphrase Trainer.");
    public static Error SessionNotFound() => Error.NotFound("The Trainer session or exercise was not found.");
    public static Error Stale() => new("TRAINER_EXERCISE_STALE", "This exercise is no longer available.", ErrorType.Conflict);
    public static Error Expired() => new("TRAINER_SESSION_EXPIRED", "This Trainer session has expired.", ErrorType.Conflict);
    public static Error Conflict() =>
        new("TRAINER_ANSWER_CONFLICT", "The exercise or idempotency key already has a different submission.", ErrorType.Conflict);
}
