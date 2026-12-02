using BandUp.Domain.Content;

namespace BandUp.Application.Features.Exams;

public sealed record AttemptDashboardLinkDto(Guid AttemptId, string PassageTitle);

public sealed record AttemptDashboardMistakesDto(QuestionType QuestionType, int Count);

public sealed record AttemptDashboardSummaryDto(
    int CompletedAttempts,
    bool HasStartedAttempts,
    AttemptDashboardLinkDto? ResumeAttempt,
    AttemptDashboardLinkDto? LatestResultWithMistakes)
{
    public IReadOnlyList<AttemptDashboardMistakesDto> LatestMistakesByType { get; init; } = [];
}
