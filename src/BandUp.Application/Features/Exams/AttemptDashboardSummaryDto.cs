namespace BandUp.Application.Features.Exams;

public sealed record AttemptDashboardLinkDto(Guid AttemptId, string PassageTitle);

public sealed record AttemptDashboardSummaryDto(
    int CompletedAttempts,
    bool HasStartedAttempts,
    AttemptDashboardLinkDto? ResumeAttempt,
    AttemptDashboardLinkDto? LatestResultWithMistakes);
