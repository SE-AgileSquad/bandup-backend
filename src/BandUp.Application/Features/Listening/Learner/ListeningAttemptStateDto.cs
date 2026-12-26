using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record ListeningSavedAnswerDto(Guid AnswerSlotId, Guid? SelectedOptionId, string? Text);

public sealed record ListeningAttemptStateDto(
    Guid AttemptId, Guid RecordingVersionId, ListeningAttemptStatus Status,
    DateTimeOffset PreparedAt, DateTimeOffset? StartedAt, DateTimeOffset? DeadlineAt,
    DateTimeOffset ServerNow, long? RemainingMs, int PlaybackPositionMs, bool IsExpired,
    ListeningRecordingDto Recording, IReadOnlyList<ListeningSavedAnswerDto> Answers)
{
    internal static ListeningAttemptStateDto From(
        ListeningAttempt attempt, ListeningRecordingDefinition recording, DateTimeOffset now)
    {
        var saved = attempt.Answers.Where(answer => answer.Outcome != ListeningAnswerOutcome.Unanswered)
            .ToDictionary(answer => answer.AnswerSlotId);
        var answers = recording.Questions.OrderBy(question => question.Number)
            .Where(question => saved.ContainsKey(question.AnswerSlotId))
            .Select(question => saved[question.AnswerSlotId])
            .Select(answer => new ListeningSavedAnswerDto(answer.AnswerSlotId, answer.SelectedOptionId, answer.Text))
            .ToArray();

        return new(attempt.Id, attempt.RecordingVersionId, attempt.Status, attempt.PreparedAt,
            attempt.StartedAt, attempt.DeadlineAt, now, attempt.RemainingMs(now), attempt.PlaybackPositionMs(now),
            attempt.IsExpired(now), ListeningRecordingDto.From(recording), answers);
    }
}
