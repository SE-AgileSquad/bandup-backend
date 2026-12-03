using BandUp.Application.Common;
using BandUp.Application.Features.Learning;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Learning;

internal sealed class LessonQueries(BandUpDbContext context) : ILessonQueries
{
    public Task<LessonDashboardProgressDto> GetDashboardProgressAsync(
        Guid userId,
        DateTimeOffset cutoff,
        IReadOnlyCollection<QuestionType> mistakeTypes,
        CancellationToken cancellationToken)
    {
        IQueryable<LessonProgress> completed = CompletedBy(userId, cutoff);
        IQueryable<Lesson> eligible = PublishedLessons()
            .Where(lesson => !completed.Any(progress => progress.LessonId == lesson.Id));
        IQueryable<LessonSummaryDto> starters = InCatalogOrder(eligible)
            .Select(lesson => new LessonSummaryDto(lesson.Id, lesson.Title, lesson.QuestionType, lesson.SortOrder));
        QuestionType[] types = [.. mistakeTypes];
        var mappings = from map in context.LessonMaps.AsNoTracking()
                       join lesson in eligible on map.LessonId equals lesson.Id
                       where map.ErrorPattern == null && types.Contains(map.QuestionType)
                       select new LessonDashboardMappingDto(map.QuestionType, lesson.Id, lesson.Title);

        // Read the count and candidates in one statement so concurrent completions cannot split them.
        return context.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(_ => new LessonDashboardProgressDto(completed.Count(), starters.FirstOrDefault(), mappings.ToList()))
            .SingleAsync(cancellationToken);
    }

    public async Task<PagedResult<LessonSummaryDto>> ListPublishedLessonsAsync(
        QuestionType? questionType,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        IQueryable<Lesson> lessons = PublishedLessons();

        if (questionType is { } type)
        {
            lessons = lessons.Where(lesson => lesson.QuestionType == type);
        }

        int totalCount = await lessons.CountAsync(cancellationToken);

        List<LessonSummaryDto> items = await InCatalogOrder(lessons)
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Select(lesson => new LessonSummaryDto(lesson.Id, lesson.Title, lesson.QuestionType, lesson.SortOrder))
            .ToListAsync(cancellationToken);

        return PagedResult<LessonSummaryDto>.Create(items, page, totalCount);
    }

    public async Task<LessonDto?> GetPublishedLessonAsync(
        Guid userId, Guid lessonId, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        IQueryable<LessonProgress> completed = CompletedBy(userId, cutoff);
        var header = await PublishedLessons()
            .Where(lesson => lesson.Id == lessonId)
            .Select(lesson => new
            {
                lesson.Id,
                lesson.Title,
                lesson.Body,
                lesson.QuestionType,
                lesson.SortOrder,
                CompletedAt = completed.Where(progress => progress.LessonId == lesson.Id)
                    .Select(progress => (DateTimeOffset?)progress.CompletedAt)
                    .SingleOrDefault(),
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            return null;
        }

        List<LessonExampleDto> examples = await context.LessonExamples
            .AsNoTracking()
            .Where(example => example.LessonId == lessonId)
            .OrderBy(example => example.SortOrder)
            .ThenBy(example => example.Id)
            .Select(example => new LessonExampleDto(example.EvidenceSentence, example.Paraphrase, example.SortOrder))
            .ToListAsync(cancellationToken);

        return new LessonDto(
            header.Id,
            header.Title,
            header.Body,
            header.QuestionType,
            header.SortOrder,
            examples,
            header.CompletedAt);
    }

    public async Task<IReadOnlyDictionary<QuestionType, Guid>> GetDefaultLessonIdsAsync(
        IReadOnlyCollection<QuestionType> questionTypes,
        CancellationToken cancellationToken)
    {
        if (questionTypes.Count == 0)
        {
            return new Dictionary<QuestionType, Guid>();
        }

        QuestionType[] types = [.. questionTypes];

        // The unique index on (question_type, error_pattern) treats null as a value, so each
        // type has at most one default mapping.
        return await (
                from map in context.LessonMaps.AsNoTracking()
                join lesson in PublishedLessons() on map.LessonId equals lesson.Id
                where map.ErrorPattern == null
                    && types.Contains(map.QuestionType)
                select new { map.QuestionType, map.LessonId })
            .ToDictionaryAsync(row => row.QuestionType, row => row.LessonId, cancellationToken);
    }

    private IQueryable<LessonProgress> CompletedBy(Guid userId, DateTimeOffset cutoff) =>
        context.LessonProgressEntries.AsNoTracking()
            .Where(progress => progress.UserId == userId && progress.CompletedAt <= cutoff);

    private IQueryable<Lesson> PublishedLessons() =>
        context.Lessons.AsNoTracking().Where(lesson => lesson.Status == LessonStatus.Published);

    private static IOrderedQueryable<Lesson> InCatalogOrder(IQueryable<Lesson> lessons) =>
        lessons.OrderBy(lesson => lesson.SortOrder).ThenBy(lesson => lesson.Title).ThenBy(lesson => lesson.Id);
}
