namespace BandUp.Domain.Content;

public enum QuestionType
{
    TrueFalseNotGiven,
    SentenceCompletion,
    SingleChoice,
    ShortAnswer,
    MatchingHeadings,
}

public static class QuestionTypeExtensions
{
    public static bool UsesOptionId(this QuestionType type) =>
        type is QuestionType.SingleChoice or QuestionType.MatchingHeadings;
}
