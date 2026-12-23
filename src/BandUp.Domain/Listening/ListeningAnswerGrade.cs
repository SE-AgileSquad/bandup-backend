namespace BandUp.Domain.Listening;

public enum ListeningAnswerOutcome
{
    Correct,
    Incorrect,
    Unanswered,
}

public enum ListeningSubmissionReason
{
    Manual,
    Deadline,
}

public readonly record struct ListeningAnswerGrade(Guid AnswerSlotId, ListeningAnswerOutcome Outcome, bool IsSingleChoice);
