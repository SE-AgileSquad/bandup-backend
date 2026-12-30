namespace BandUp.Domain.Exams;

public enum ReadingErrorPattern
{
    TrueAsFalse,
    TrueAsNotGiven,
    FalseAsTrue,
    FalseAsNotGiven,
    NotGivenAsTrue,
    NotGivenAsFalse,
    Unanswered,
    InvalidTfngAnswer,
    IncorrectCompletion,
    IncorrectSelection,
    IncorrectShortAnswer,
    WordLimitExceeded,
}
