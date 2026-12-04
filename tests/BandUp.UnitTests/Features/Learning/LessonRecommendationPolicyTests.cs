using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Learning;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.UnitTests.Features.Learning;

public sealed class LessonRecommendationPolicyTests
{
    private static readonly DateTimeOffset SubmittedAt = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    private const QuestionType Tfng = QuestionType.TrueFalseNotGiven;
    private const QuestionType Completion = QuestionType.SentenceCompletion;

    [Theory]
    [InlineData(-1, LessonRecommendationAction.Review)]
    [InlineData(0, null)]
    [InlineData(1, null)]
    public void Completion_Must_Precede_The_Mistake_Strictly(int minutes, LessonRecommendationAction? action)
    {
        LessonDashboardMappingDto mapping = Mapping(Tfng, ReadingErrorPattern.TrueAsFalse,
            SubmittedAt.AddMinutes(minutes));

        var result = LessonRecommendationPolicy.ForMistake(Tfng, ReadingErrorPattern.TrueAsFalse, SubmittedAt, [mapping]);
        var dashboard = LessonRecommendationPolicy.ForDashboard(
            Attempt([Performance(Tfng, 1, 1)], [new(Tfng, ReadingErrorPattern.TrueAsFalse, 1)]), new(1, null, [mapping]));

        Assert.Equal(mapping.LessonId, result.RelatedLessonId);
        Assert.Equal(action, result.Recommendation?.Action);
        Assert.Equal(result.Recommendation, dashboard?.Recommendation);
        Assert.Equal(action.HasValue ? LessonRecommendationReason.MistakeAfterCompletion : (LessonRecommendationReason?)null,
            result.Recommendation?.ReasonCode);
    }

    [Fact]
    public void Ranking_Uses_Unrounded_Priority_With_Sample_Smoothing()
    {
        LessonDashboardMappingDto tfng = Mapping(Tfng);
        LessonDashboardMappingDto completion = Mapping(Completion);
        AttemptDashboardSummaryDto exams = Attempt([Performance(Tfng, 6, 3), Performance(Completion, 2, 2)], []);

        var result = LessonRecommendationPolicy.ForDashboard(exams, new(0, null, [tfng, completion]));

        Assert.Equal(completion.LessonId, result?.Recommendation.LessonId);
    }

    [Fact]
    public void Ranking_Handles_Ties_Frequency_And_Duplicate_Ineligible_Lessons()
    {
        LessonDashboardMappingDto first = Mapping(Tfng, ReadingErrorPattern.TrueAsFalse, SubmittedAt);
        LessonDashboardMappingDto duplicate = first with { ErrorPattern = nameof(ReadingErrorPattern.TrueAsNotGiven) };
        LessonDashboardMappingDto otherPattern = Mapping(Tfng, ReadingErrorPattern.FalseAsTrue);
        LessonDashboardMappingDto fallback = Mapping(Tfng);
        LessonDashboardMappingDto completion = Mapping(Completion);
        AttemptDashboardSummaryDto exams = Attempt([Performance(Completion, 8, 5), Performance(Tfng, 8, 5)],
            [new(Tfng, ReadingErrorPattern.FalseAsTrue, 1), new(Tfng, ReadingErrorPattern.TrueAsNotGiven, 2),
             new(Tfng, ReadingErrorPattern.TrueAsFalse, 2)]);

        var initial = LessonRecommendationPolicy.ForDashboard(exams,
            new(1, null, [fallback, completion, otherPattern, duplicate, first]));
        var tied = LessonRecommendationPolicy.ForDashboard(exams,
            new(0, null, [fallback, completion, otherPattern, duplicate with { CompletedAt = null },
                first with { CompletedAt = null }]));

        Assert.Equal(otherPattern.LessonId, initial?.Recommendation.LessonId);
        Assert.Equal(ReadingErrorPattern.FalseAsTrue, initial?.Recommendation.ErrorPattern);
        Assert.Equal(ReadingErrorPattern.TrueAsFalse, tied?.Recommendation.ErrorPattern);
    }

    [Fact]
    public void Missing_And_Ineligible_Mappings_Allow_The_Next_Candidate()
    {
        LessonDashboardMappingDto stale = Mapping(Tfng, ReadingErrorPattern.TrueAsFalse, SubmittedAt);
        LessonDashboardMappingDto fallback = Mapping(Tfng);
        LessonDashboardMappingDto otherType = Mapping(Completion);
        AttemptDashboardSummaryDto exams = Attempt([Performance(Tfng, 4, 4), Performance(Completion, 3, 1)],
            [new(Tfng, ReadingErrorPattern.TrueAsNotGiven, 3), new(Tfng, ReadingErrorPattern.TrueAsFalse, 1)]);

        var afterMissingAndStale = LessonRecommendationPolicy.ForDashboard(exams,
            new(1, null, [stale, fallback, otherType]));
        var afterSkippingType = LessonRecommendationPolicy.ForDashboard(exams, new(1, null, [stale, otherType]));

        Assert.Equal(fallback.LessonId, afterMissingAndStale?.Recommendation.LessonId);
        Assert.Equal(otherType.LessonId, afterSkippingType?.Recommendation.LessonId);
    }

    [Fact]
    public void Unanswered_Uses_Only_Type_Fallback_And_Perfect_Result_Uses_Starter()
    {
        LessonDashboardMappingDto unsupported = Mapping(Tfng, ReadingErrorPattern.Unanswered);
        LessonDashboardMappingDto fallback = Mapping(Tfng);
        LessonSummaryDto starter = new(Guid.NewGuid(), "Starter", Completion, 0);
        LessonDashboardProgressDto progress = new(0, starter, [unsupported, fallback]);

        var review = LessonRecommendationPolicy.ForMistake(Tfng, ReadingErrorPattern.Unanswered, SubmittedAt,
            progress.MappedLessons);
        var dashboard = LessonRecommendationPolicy.ForDashboard(
            Attempt([Performance(Tfng, 1, 1)], [new(Tfng, ReadingErrorPattern.Unanswered, 1)]), progress);
        var perfect = LessonRecommendationPolicy.ForDashboard(Attempt([Performance(Tfng, 1, 0)], []), progress);

        Assert.Equal(fallback.LessonId, review.RelatedLessonId);
        Assert.Equal(LessonRecommendationReason.QuestionTypeFallback, review.Recommendation?.ReasonCode);
        Assert.Null(review.Recommendation?.ErrorPattern);
        Assert.Equal(review.Recommendation, dashboard?.Recommendation);
        Assert.Equal(starter.Id, perfect?.Recommendation.LessonId);
        Assert.Null(LessonRecommendationPolicy.ForDashboard(Attempt([], []), progress with { Starter = null }));
    }

    private static LessonDashboardMappingDto Mapping(
        QuestionType type, ReadingErrorPattern? pattern = null, DateTimeOffset? completedAt = null) =>
        new(type, Guid.NewGuid(), "Mapped lesson", pattern?.ToString(), completedAt);

    private static QuestionTypePerformanceDto Performance(QuestionType type, int total, int errors) =>
        new(type, total, total - errors, errors, 0, 100m * (total - errors) / total);

    private static AttemptDashboardSummaryDto Attempt(
        IReadOnlyList<QuestionTypePerformanceDto> performance, IReadOnlyList<ErrorPatternCountDto> patterns) =>
        new(1, true, null, null)
        {
            LatestMistakeAt = SubmittedAt,
            QuestionTypePerformance = performance,
            ErrorPatterns = patterns,
        };
}
