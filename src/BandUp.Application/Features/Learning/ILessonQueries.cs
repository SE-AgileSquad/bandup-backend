using BandUp.Application.Common;
using BandUp.Domain.Content;

namespace BandUp.Application.Features.Learning;

/// <summary>
/// Learner-facing reads of lessons. Only published lessons are returned.
/// </summary>
public interface ILessonQueries
{
    Task<IReadOnlyDictionary<Guid, Guid>> GetQuestionLessonIdsAsync(
        IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken);

    Task<LessonDashboardProgressDto> GetDashboardProgressAsync(
        Guid userId,
        DateTimeOffset cutoff,
        IReadOnlyCollection<QuestionType> mistakeTypes,
        CancellationToken cancellationToken);

    Task<PagedResult<LessonSummaryDto>> ListPublishedLessonsAsync(
        Guid userId,
        DateTimeOffset cutoff,
        QuestionType? questionType,
        PageRequest page,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<LessonDashboardMappingDto>> GetQuestionRecommendationMappingsAsync(
        Guid userId, DateTimeOffset cutoff, IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken);

    Task<LessonDto?> GetPublishedLessonAsync(
        Guid userId, Guid lessonId, DateTimeOffset cutoff, CancellationToken cancellationToken);

}
