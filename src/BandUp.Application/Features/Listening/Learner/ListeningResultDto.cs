using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record ListeningResultDto(
    Guid AttemptId, Guid RecordingVersionId, ListeningAttemptStatus Status,
    int RawScore, int TotalQuestions, int CorrectCount, int IncorrectCount, int UnansweredCount,
    DateTimeOffset SubmittedAt, ListeningSubmissionReason SubmissionReason)
{
    internal static ListeningResultDto From(ListeningAttempt attempt) => new(
        attempt.Id, attempt.RecordingVersionId, attempt.Status, attempt.CorrectCount, ListeningAttempt.QuestionsPerPart,
        attempt.CorrectCount, attempt.IncorrectCount, attempt.UnansweredCount,
        attempt.SubmittedAt ?? throw new InvalidOperationException("A finalized attempt requires a submission time."),
        attempt.SubmissionReason ?? throw new InvalidOperationException("A finalized attempt requires a submission reason."));
}
