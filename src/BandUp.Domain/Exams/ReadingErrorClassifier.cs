using BandUp.Domain.Content;

namespace BandUp.Domain.Exams;

public static class ReadingErrorClassifier
{
    /// <summary>Classifies the stored grading outcome using the key from the attempt's passage version.</summary>
    public static ReadingErrorPattern? Classify(
        QuestionType type, string correctAnswer, string? selectedAnswer, bool isCorrect, AnswerWordLimit? wordLimit = null)
    {
        if (isCorrect)
        {
            return null;
        }

        string selected = AnswerMatcher.Normalize(selectedAnswer);
        if (selected.Length == 0)
        {
            return ReadingErrorPattern.Unanswered;
        }

        if (wordLimit?.Allows(selected) == false)
        {
            return ReadingErrorPattern.WordLimitExceeded;
        }

        return type switch
        {
            QuestionType.TrueFalseNotGiven => (AnswerMatcher.Normalize(correctAnswer), selected) switch
            {
                ("TRUE", "FALSE") => ReadingErrorPattern.TrueAsFalse,
                ("TRUE", "NOT GIVEN") => ReadingErrorPattern.TrueAsNotGiven,
                ("FALSE", "TRUE") => ReadingErrorPattern.FalseAsTrue,
                ("FALSE", "NOT GIVEN") => ReadingErrorPattern.FalseAsNotGiven,
                ("NOT GIVEN", "TRUE") => ReadingErrorPattern.NotGivenAsTrue,
                ("NOT GIVEN", "FALSE") => ReadingErrorPattern.NotGivenAsFalse,
                (_, not ("TRUE" or "FALSE" or "NOT GIVEN")) => ReadingErrorPattern.InvalidTfngAnswer,
                _ => null,
            },
            QuestionType.SentenceCompletion => ReadingErrorPattern.IncorrectCompletion,
            QuestionType.SingleChoice or QuestionType.MatchingHeadings => ReadingErrorPattern.IncorrectSelection,
            QuestionType.ShortAnswer => ReadingErrorPattern.IncorrectShortAnswer,
            _ => null,
        };
    }
}
