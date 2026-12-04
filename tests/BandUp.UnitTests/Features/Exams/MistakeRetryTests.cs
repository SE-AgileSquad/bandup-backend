using BandUp.Application.Features.Exams.Mistakes;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.UnitTests.Features.Exams;

public sealed class MistakeRetryTests
{
    [Theory]
    [InlineData(QuestionType.TrueFalseNotGiven, "Not Given", "  NOT\t GIVEN ", true)]
    [InlineData(QuestionType.TrueFalseNotGiven, "True", "False", false)]
    [InlineData(QuestionType.SentenceCompletion, "nests", "A  Nest", true)]
    [InlineData(QuestionType.SentenceCompletion, "nests", "wrong", false)]
    public void Grades_With_The_Exam_Matcher_And_Preserves_The_Exact_Request(
        QuestionType type, string correct, string selected, bool expected)
    {
        Guid attemptId = Guid.NewGuid();
        Guid questionId = Guid.NewGuid();
        ScoringKey key = new(questionId, type, correct, type == QuestionType.SentenceCompletion ? ["a nest"] : []);
        DateTimeOffset now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.FromHours(3)).AddTicks(123);

        MistakeRetry retry = MistakeRetry.Grade(attemptId, key, selected, "request", now);

        Assert.Equal(attemptId, retry.AttemptId);
        Assert.Equal(questionId, retry.QuestionId);
        Assert.Equal(expected, retry.IsCorrect);
        Assert.Equal(selected, retry.SelectedAnswer);
        Assert.Equal(now.ToUniversalTime().AddTicks(-3), retry.RetriedAt);
        Assert.Equal(TimeSpan.Zero, retry.RetriedAt.Offset);
        Assert.True(retry.MatchesAnswer(selected));
        Assert.False(retry.MatchesAnswer(selected + " "));
    }

    [Theory]
    [InlineData(null, MistakePracticeStatus.NotPracticed)]
    [InlineData(false, MistakePracticeStatus.NeedsPractice)]
    [InlineData(true, MistakePracticeStatus.AnsweredCorrectly)]
    public void Progress_Status_Uses_The_Latest_Outcome(bool? lastCorrect, MistakePracticeStatus status)
    {
        DateTimeOffset? lastAt = lastCorrect.HasValue ? DateTimeOffset.UnixEpoch : null;
        int count = lastCorrect.HasValue ? 2 : 0;
        int correctCount = lastCorrect.HasValue ? 1 : 0;

        Assert.Equal(new MistakePracticeProgress(status, count, correctCount, lastAt),
            MistakePracticeProgress.From(count, correctCount, lastAt, lastCorrect));
    }
}
