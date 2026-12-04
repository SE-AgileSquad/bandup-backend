using BandUp.Application.Features.Learning;
using BandUp.Application.Features.Learning.Admin.Mappings;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Learning;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfAdminLessonMappingStore(BandUpDbContext context) : IAdminLessonMappingStore
{
    public async Task<IReadOnlyList<LessonMappingRow>> GetAsync(CancellationToken cancellationToken)
    {
        var selected = await (from map in context.LessonMaps.AsNoTracking()
            join lesson in context.Lessons.AsNoTracking() on map.LessonId equals lesson.Id
            select new { map.QuestionType, map.ErrorPattern,
                Lesson = new MappedLesson(lesson.Id, lesson.Title, lesson.Status) })
            .ToListAsync(cancellationToken);
        var defaults = selected.Where(item => item.ErrorPattern is null)
            .ToDictionary(item => item.QuestionType, item => item.Lesson);
        var patterns = selected.Where(item => item.ErrorPattern is not null)
            .ToDictionary(item => (item.QuestionType, item.ErrorPattern!), item => item.Lesson);
        var options = await context.Lessons.AsNoTracking().Where(lesson => lesson.Status == LessonStatus.Published)
            .OrderBy(lesson => lesson.SortOrder).ThenBy(lesson => lesson.Title).ThenBy(lesson => lesson.Id)
            .Select(lesson => new { lesson.QuestionType, Option = new LessonMappingOption(lesson.Id, lesson.Title) })
            .ToListAsync(cancellationToken);
        return Enum.GetValues<QuestionType>().Select(type =>
        {
            ReadingErrorPattern[] supported = Enum.GetValues<ReadingErrorPattern>()
                .Where(pattern => LessonRecommendationPolicy.SupportsPattern(type, pattern)).ToArray();
            return new LessonMappingRow(type, defaults.GetValueOrDefault(type),
                options.Where(item => item.QuestionType == type).Select(item => item.Option).ToArray())
            {
                SupportedErrorPatterns = supported,
                PatternMappings = [.. from pattern in supported
                                      let lesson = patterns.GetValueOrDefault((type, pattern.ToString()))
                                      where lesson is not null
                                      select new PatternLessonMapping(pattern, lesson!)],
            };
        }).ToArray();
    }

    public Task LockChangesAsync(CancellationToken cancellationToken) =>
        // Serialize even the first save, when there are no mapping rows to lock yet.
        context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({42412}, {1})", cancellationToken);

    public async Task<IReadOnlyList<Lesson>> LoadLessonsForUpdateAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0)
        {
            return [];
        }

        // Lesson editing/archiving uses the same row locks. Lock in ID order for batch saves.
        return await context.Lessons.FromSqlInterpolated(
                $"SELECT * FROM learning.lessons WHERE id = ANY({ids}) ORDER BY id FOR UPDATE")
            .ToListAsync(cancellationToken);
    }

    public async Task SetMappingsAsync(IReadOnlyList<LessonMappingSelection> selections,
        IReadOnlyList<Lesson> lessons, CancellationToken cancellationToken)
    {
        List<LessonMap> mappings = await context.LessonMaps.ToListAsync(cancellationToken);
        foreach (LessonMappingSelection selection in selections)
        {
            string? pattern = selection.ErrorPattern?.ToString();
            LessonMap? existing = mappings.SingleOrDefault(map =>
                map.QuestionType == selection.QuestionType && map.ErrorPattern == pattern);
            if (selection.LessonId is not { } id)
            {
                if (existing is not null)
                {
                    context.LessonMaps.Remove(existing);
                }
                continue;
            }

            Lesson lesson = lessons.Single(item => item.Id == id);
            if (existing is null)
            {
                context.LessonMaps.Add(LessonMap.Create(lesson, pattern));
            }
            else
            {
                existing.ChangeLesson(lesson);
            }
        }
    }
}
