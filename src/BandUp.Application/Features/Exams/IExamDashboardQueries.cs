using BandUp.Domain.Content;

namespace BandUp.Application.Features.Exams;

public sealed record ExamDashboardBandDto(Guid AttemptId, DateTimeOffset SubmittedAt, decimal EstimatedBand);
public sealed record ExamDashboardWeek(DateOnly WeekStart, DateTimeOffset StartInclusive, DateTimeOffset EndExclusive);
public sealed record ExamDashboardWeeklyBandDto(DateOnly WeekStart, Guid? AttemptId, decimal? EstimatedBand);
public sealed record ExamDashboardTrendDto(ExamDashboardBandDto? Latest, IReadOnlyList<ExamDashboardWeeklyBandDto> Weeks);
public sealed record ExamDashboardTypeCountsDto(QuestionType QuestionType, long CorrectAnswers, long TotalQuestions);
public sealed record ExamDashboardAccuracyDto(
    long CorrectAnswers, long TotalQuestions, IReadOnlyList<ExamDashboardTypeCountsDto> ByQuestionType);

/// <summary>Owner-scoped submitted results; UTC boundaries are resolved by the caller's calendar.</summary>
public interface IExamDashboardQueries
{
    Task<ExamDashboardTrendDto> GetTrendAsync(
        Guid owner, IReadOnlyList<ExamDashboardWeek> weeks, DateTimeOffset cutoff, CancellationToken ct);
    Task<ExamDashboardAccuracyDto> GetAccuracyAsync(
        Guid owner, DateTimeOffset start, DateTimeOffset end, DateTimeOffset cutoff, CancellationToken ct);
    Task<Guid?> FindLatestSubmittedIdAsync(Guid owner, DateTimeOffset cutoff, CancellationToken ct);
}
