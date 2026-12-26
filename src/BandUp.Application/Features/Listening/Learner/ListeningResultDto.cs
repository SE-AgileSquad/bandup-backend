using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record ListeningResultDto(
    Guid AttemptId, Guid RecordingVersionId, ListeningAttemptStatus Status,
    int RawScore, int TotalQuestions, int CorrectCount, int IncorrectCount, int UnansweredCount,
    DateTimeOffset SubmittedAt, ListeningSubmissionReason SubmissionReason,
    ListeningQuestionTypeBreakdownDto? QuestionTypeBreakdown)
{
    internal static ListeningResultDto From(ListeningAttempt attempt, ListeningRecordingDefinition? recording = null) => new(
        attempt.Id, attempt.RecordingVersionId, attempt.Status, attempt.CorrectCount, ListeningAttempt.QuestionsPerPart,
        attempt.CorrectCount, attempt.IncorrectCount, attempt.UnansweredCount,
        attempt.SubmittedAt ?? throw new InvalidOperationException("A finalized attempt requires a submission time."),
        attempt.SubmissionReason ?? throw new InvalidOperationException("A finalized attempt requires a submission reason."),
        ListeningQuestionTypeBreakdownDto.From(attempt, recording));

    internal static async Task<ListeningResultDto> FromStoredAsync(ListeningAttempt attempt,
        IListeningContentReader? content, CancellationToken cancellationToken)
    {
        // New submissions persist the breakdown. Legacy attempts can derive it from their retained version.
        var recording = attempt.SingleChoiceQuestionCount is null && content is not null
            ? await content.GetVersionAsync(attempt.RecordingVersionId, cancellationToken) : null;
        return From(attempt, recording);
    }
}

public sealed record ListeningQuestionTypeScoreDto(int CorrectCount, int TotalQuestions);

public sealed record ListeningQuestionTypeBreakdownDto(
    ListeningQuestionTypeScoreDto SingleChoice, ListeningQuestionTypeScoreDto SentenceCompletion)
{
    internal static ListeningQuestionTypeBreakdownDto? From(ListeningAttempt attempt, ListeningRecordingDefinition? recording)
    {
        if (attempt.SingleChoiceQuestionCount is int total && attempt.SingleChoiceCorrectCount is int correct)
        {
            return new(new(correct, total), new(attempt.CorrectCount - correct, ListeningAttempt.QuestionsPerPart - total));
        }

        if (recording is null || !ListeningAttemptContent.MatchesSubmitted(recording, attempt))
        {
            return null;
        }

        var singleChoiceSlots = recording.Questions.Where(question => question.Type == ListeningQuestionType.SingleChoice)
            .Select(question => question.AnswerSlotId).ToHashSet();
        int singleChoiceCorrect = attempt.Answers.Count(answer => singleChoiceSlots.Contains(answer.AnswerSlotId) &&
            answer.Outcome == ListeningAnswerOutcome.Correct);
        return new(new(singleChoiceCorrect, singleChoiceSlots.Count),
            new(attempt.CorrectCount - singleChoiceCorrect, ListeningAttempt.QuestionsPerPart - singleChoiceSlots.Count));
    }
}
