using BandUp.Domain.Content;

namespace BandUp.Application.Features.Learning;

public sealed record LessonDashboardMappingDto(
    QuestionType QuestionType, Guid LessonId, string Title, string? ErrorPattern, DateTimeOffset? CompletedAt)
{
    public Guid? QuestionId { get; init; }
}

public sealed record LessonDashboardProgressDto(
    int CompletedLessons, LessonSummaryDto? Starter, IReadOnlyList<LessonDashboardMappingDto> MappedLessons);
