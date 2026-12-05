namespace BandUp.Application.Features.Exams;

public sealed record AttemptDashboardLinkDto(Guid AttemptId, string PassageTitle);

public sealed record AttemptDashboardSummaryDto(
    int CompletedAttempts,
    bool HasStartedAttempts,
    AttemptDashboardLinkDto? ResumeAttempt,
    AttemptDashboardLinkDto? LatestResultWithMistakes)
{
    public DateTimeOffset? LatestMistakeAt { get; init; }
    public IReadOnlyList<Guid> MistakeQuestionIds { get; init; } = [];
    public IReadOnlyList<QuestionTypePerformanceDto> QuestionTypePerformance { get; init; } = [];
    public IReadOnlyList<ErrorPatternCountDto> ErrorPatterns { get; init; } = [];
}
