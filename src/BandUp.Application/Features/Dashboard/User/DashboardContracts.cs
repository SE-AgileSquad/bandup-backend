using System.Text.Json.Serialization;
using BandUp.Application.Features.Exams;
using BandUp.Application.Features.Learning;
using BandUp.Application.Features.Vocabulary;
using BandUp.Application.Features.Writing;
using BandUp.Domain.Content;
using BandUp.Domain.Writing;

namespace BandUp.Application.Features.Dashboard.User;

public sealed record DashboardQueryParameters(string? TimeZone = null);

public sealed record DashboardContextDto(DateTimeOffset GeneratedAt, string TimeZone, DateOnly Today);

/// <summary>Dates belong to Context.TimeZone; the end date is exclusive.</summary>
public sealed record DashboardDateRangeDto(DateOnly StartDate, DateOnly EndDateExclusive);

public enum DashboardWidgetState { Ready, Empty, Unavailable }

/// <summary>Request failures use ProblemDetails, never an Empty or Unavailable success response.</summary>
public sealed record DashboardWidgetDto<T> where T : class
{
    public DashboardWidgetDto(DashboardWidgetState state, T? data, string? reasonCode = null)
    {
        if (!Enum.IsDefined(state) ||
            (state == DashboardWidgetState.Ready && (data is null || reasonCode is not null)) ||
            (state == DashboardWidgetState.Empty && (data is not null || reasonCode is not null)) ||
            (state == DashboardWidgetState.Unavailable && (data is not null || string.IsNullOrWhiteSpace(reasonCode))))
        {
            throw new ArgumentException("The widget state, data and reason must describe the same outcome.");
        }

        State = state;
        Data = data;
        ReasonCode = reasonCode;
    }

    public DashboardWidgetState State { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public T? Data { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasonCode { get; }

    public static DashboardWidgetDto<T> Ready(T data) => new(DashboardWidgetState.Ready, data);
    public static DashboardWidgetDto<T> Empty() => new(DashboardWidgetState.Empty, null);
    public static DashboardWidgetDto<T> Unavailable(string reasonCode) =>
        new(DashboardWidgetState.Unavailable, null, reasonCode);
}

public enum DashboardExperienceState { NewLearner, Active }
public enum DashboardActionKind
{
    StartLesson, StartReading, ResumeReading, ReviewReadingResult, ReviewVocabulary, ReviewParaphrases, PracticeMistakes
}
public enum DashboardLessonReason { Starter, ReadingMistakes }

public sealed record DashboardLearnerDto(Guid Id, string DisplayName);
public sealed record DashboardCreditsDto(int Balance);
public sealed record DashboardNextActionDto(DashboardActionKind Kind, string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ResourceId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LessonRecommendationDto? Recommendation { get; init; }
}

public sealed record DashboardSuggestedLessonDto(Guid LessonId, string Title, DashboardLessonReason Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] QuestionType? QuestionType = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LessonRecommendationDto? Recommendation { get; init; }
}

public sealed record DashboardCapabilitiesDto(
    bool LessonProgressTracking,
    bool ReviewHistory,
    bool StudyTimeTracking,
    bool ParaphraseReviews,
    bool WritingSubmissionEnabled)
{
    public bool ReviewSummary { get; init; }
}

public sealed record DashboardSummaryDto(
    DashboardContextDto Context,
    DashboardLearnerDto Learner,
    DashboardCreditsDto WritingCredits,
    int CompletedReadingAttempts,
    int CompletedLessons,
    DashboardExperienceState ExperienceState,
    DashboardCapabilitiesDto Capabilities,
    IReadOnlyList<DashboardNextActionDto> NextActions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DashboardSuggestedLessonDto? SuggestedLesson)
{
    public int MistakesNeedingPracticeCount { get; init; }
}

public sealed record DashboardReviewsResponse(
    DashboardContextDto Context,
    DashboardDateRangeDto Period,
    DashboardWidgetDto<VocabularyDashboardReviewsDto> Reviews);

public sealed record DashboardReadingTrendResponse(
    DashboardContextDto Context,
    DashboardDateRangeDto Period,
    DashboardWidgetDto<DashboardReadingTrendDto> ReadingTrend);

public sealed record DashboardReadingTrendDto(
    Guid LatestAttemptId,
    DateTimeOffset LatestSubmittedAt,
    decimal LatestEstimatedBand,
    IReadOnlyList<DashboardReadingBandPointDto> Points)
{
    public string ScoreLabel => DashboardMetricRules.EstimatedScoreLabel;
}

public sealed record DashboardReadingBandPointDto(
    DateOnly WeekStart,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? EstimatedBand,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? AttemptId);

public sealed record DashboardReadingAccuracyResponse(
    DashboardContextDto Context,
    DashboardDateRangeDto Period,
    DashboardWidgetDto<DashboardReadingAccuracyDto> ReadingAccuracy);

public sealed record DashboardReadingAccuracyDto(
    long CorrectAnswers,
    long TotalQuestions,
    decimal AccuracyPercent,
    IReadOnlyList<DashboardQuestionTypeAccuracyDto> ByQuestionType);

public sealed record DashboardQuestionTypeAccuracyDto(
    QuestionType QuestionType,
    long CorrectAnswers,
    long TotalQuestions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? AccuracyPercent);

public sealed record DashboardLatestReadingResponse(
    DashboardContextDto Context,
    DashboardWidgetDto<DashboardLatestReadingDto> LatestReading);

public sealed record DashboardLatestReadingDto(
    Guid AttemptId,
    Guid PassageId,
    string PassageTitle,
    DateTimeOffset SubmittedAt,
    int RawScore,
    int TotalQuestions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? EstimatedBand,
    IReadOnlyList<QuestionResultDto> Mistakes)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeadingLayout? HeadingLayout { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ScoreLabel => EstimatedBand.HasValue ? DashboardMetricRules.EstimatedScoreLabel : null;
}

public sealed record DashboardLatestWritingResponse(
    DashboardContextDto Context,
    DashboardWidgetDto<DashboardLatestWritingDto> LatestWriting);

public sealed record DashboardWritingSubmissionDto(
    Guid SubmissionId,
    Guid PromptId,
    string Title,
    WritingEvaluationStatus Status,
    DateTimeOffset SubmittedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? CompletedAt = null);

public sealed record DashboardLatestWritingDto(
    DashboardWritingSubmissionDto LatestSubmission,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    DashboardWritingFeedbackPreviewDto? LatestSuccessfulFeedback);

/// <summary>Scores only; original essays, excerpts and feedback prose stay on Writing routes.</summary>
public sealed record DashboardWritingFeedbackPreviewDto(
    Guid SubmissionId,
    Guid PromptId,
    string Title,
    DateTimeOffset CompletedAt,
    decimal EstimatedOverallBand,
    DashboardWritingCriterionScoresDto Criteria)
{
    public string ScoreLabel => WritingFeedbackDto.EstimatedLabel;
}

public sealed record DashboardWritingCriterionScoresDto(decimal Tr, decimal Cc, decimal Lr, decimal Gra);
