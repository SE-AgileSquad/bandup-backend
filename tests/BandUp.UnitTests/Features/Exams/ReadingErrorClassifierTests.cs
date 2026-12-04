using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using Shouldly;

namespace BandUp.UnitTests.Features.Exams;

public sealed class ReadingErrorClassifierTests
{
    [Theory]
    [InlineData("True", " false ", ReadingErrorPattern.TrueAsFalse)]
    [InlineData("True", " not\t  given ", ReadingErrorPattern.TrueAsNotGiven)]
    [InlineData("False", "TRUE", ReadingErrorPattern.FalseAsTrue)]
    [InlineData("False", "Not Given", ReadingErrorPattern.FalseAsNotGiven)]
    [InlineData("Not Given", "true", ReadingErrorPattern.NotGivenAsTrue)]
    [InlineData(" NOT   GIVEN ", "False", ReadingErrorPattern.NotGivenAsFalse)]
    public void Classifies_Tfng_By_Normalized_Key_Then_Selected_Answer(
        string correctAnswer, string selectedAnswer, ReadingErrorPattern expected)
    {
        ReadingErrorClassifier.Classify(QuestionType.TrueFalseNotGiven, correctAnswer, selectedAnswer, false)
            .ShouldBe(expected);
    }

    [Theory]
    [InlineData(QuestionType.TrueFalseNotGiven, "True", null, ReadingErrorPattern.Unanswered)]
    [InlineData(QuestionType.TrueFalseNotGiven, "True", " ", ReadingErrorPattern.Unanswered)]
    [InlineData(QuestionType.TrueFalseNotGiven, "True", "NG", ReadingErrorPattern.InvalidTfngAnswer)]
    [InlineData(QuestionType.SentenceCompletion, "nests", null, ReadingErrorPattern.Unanswered)]
    [InlineData(QuestionType.SentenceCompletion, "nests", "nest", ReadingErrorPattern.IncorrectCompletion)]
    public void Classifies_Other_Observable_Outcomes(
        QuestionType type, string correctAnswer, string? selectedAnswer, ReadingErrorPattern expected)
    {
        ReadingErrorClassifier.Classify(type, correctAnswer, selectedAnswer, false).ShouldBe(expected);
    }

    [Theory]
    [InlineData(QuestionType.TrueFalseNotGiven, "Not Given", " NOT   given ")]
    [InlineData(QuestionType.TrueFalseNotGiven, "True", "False")]
    [InlineData(QuestionType.SentenceCompletion, "nests", " A  Nest ")]
    public void A_Stored_Correct_Grade_Has_No_Pattern(
        QuestionType type, string correctAnswer, string selectedAnswer)
    {
        ReadingErrorClassifier.Classify(type, correctAnswer, selectedAnswer, true).ShouldBeNull();
    }
}
