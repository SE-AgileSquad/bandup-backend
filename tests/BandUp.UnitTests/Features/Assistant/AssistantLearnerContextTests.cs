using BandUp.Application.Features.Assistant;
using BandUp.Application.Features.Exams;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace BandUp.UnitTests.Features.Assistant;

public sealed class AssistantLearnerContextTests
{
    [Fact]
    public async Task UsesUtcBoundariesWeightedCountsAndOnlyRelevantBoundedPatterns()
    {
        var ct = TestContext.Current.CancellationToken;
        var now = new DateTimeOffset(2026, 12, 19, 16, 20, 0, TimeSpan.Zero);
        var owner = Guid.NewGuid();
        var exams = Substitute.For<IExamDashboardQueries>();
        var attempts = Substitute.For<IAttemptQueries>();
        exams.GetAccuracyAsync(owner, new(2026, 11, 20, 0, 0, 0, TimeSpan.Zero),
                new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero), now, ct)
            .Returns(new ExamDashboardAccuracyDto(16, 20, [new(QuestionType.TrueFalseNotGiven, 9, 12),
                new(QuestionType.SentenceCompletion, 7, 8)]));
        attempts.GetDashboardSummaryAsync(owner, now, ct).Returns(new AttemptDashboardSummaryDto(2, true, null,
            new(Guid.NewGuid(), "private passage title"))
        {
            ErrorPatterns =
            [
                new(QuestionType.SentenceCompletion, ReadingErrorPattern.IncorrectCompletion, 9),
                new(QuestionType.TrueFalseNotGiven, ReadingErrorPattern.NotGivenAsFalse, 4),
                new(QuestionType.TrueFalseNotGiven, ReadingErrorPattern.Unanswered, 3),
                new(QuestionType.TrueFalseNotGiven, ReadingErrorPattern.FalseAsTrue, 1),
            ],
        });

        var context = new AssistantLearnerContext(exams, attempts, new FakeTimeProvider(now));
        var metrics = Assert.Single(await context.ReadAsync(owner, "What should I practice for T/F/NG?", ct));
        Assert.Equal(QuestionType.TrueFalseNotGiven, metrics.QuestionType);
        Assert.Equal(75m, metrics.AccuracyPercent);
        Assert.Equal(new[]
        {
            new AssistantPattern(ReadingErrorPattern.NotGivenAsFalse, 4),
            new AssistantPattern(ReadingErrorPattern.Unanswered, 3),
        }, metrics.ErrorPatterns);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(2L)]
    public async Task InsufficientSamplesRemainNeutralWithoutReadingMistakes(long total)
    {
        var ct = TestContext.Current.CancellationToken;
        var exams = Substitute.For<IExamDashboardQueries>();
        var attempts = Substitute.For<IAttemptQueries>();
        var owner = Guid.NewGuid();
        exams.GetAccuracyAsync(owner, Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), ct)
            .Returns(new ExamDashboardAccuracyDto(total, total, [new(QuestionType.SentenceCompletion, total, total)]));
        var context = new AssistantLearnerContext(exams, attempts, new FakeTimeProvider());
        Assert.Empty(await context.ReadAsync(owner, "How do I answer sentence completion questions?", ct));
        Assert.Empty(attempts.ReceivedCalls());
    }

    [Fact]
    public async Task GeneralQuestionsDoNotLoadLearnerHistory()
    {
        var exams = Substitute.For<IExamDashboardQueries>();
        var attempts = Substitute.For<IAttemptQueries>();
        var context = new AssistantLearnerContext(exams, attempts, new FakeTimeProvider());
        Assert.Empty(await context.ReadAsync(Guid.NewGuid(), "Do birds build nests in spring?", TestContext.Current.CancellationToken));
        Assert.Empty(exams.ReceivedCalls());
        Assert.Empty(attempts.ReceivedCalls());
    }
}
