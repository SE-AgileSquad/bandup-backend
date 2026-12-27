using BandUp.Application.Features.Media.Learner;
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
            .Select(lesson => new LessonSummaryDto(lesson.Id, lesson.Title, lesson.QuestionType, lesson.SortOrder)
            {
                Photo = context.MediaImages.Where(image => image.Id == lesson.PhotoId)
                    .Select(image => new ContentPhotoDto(image.Id, "/api/lessons/" + lesson.Id + "/photo", image.ContentType, image.SizeBytes))
                    .SingleOrDefault(),
            });
        var latest = context.Attempts.AsNoTracking().Where(attempt => attempt.UserId == userId
            && attempt.Status == BandUp.Domain.Exams.AttemptStatus.Submitted && attempt.SubmittedAt <= cutoff)
            .OrderByDescending(attempt => attempt.SubmittedAt).ThenByDescending(attempt => attempt.Id).Take(1);
        var mappings = RecommendationMappings(completed, [.. mistakeTypes]).Where(mapping =>
            latest.Any(attempt => context.Questions.Any(question => question.Id == mapping.QuestionId
                && question.PassageId == attempt.PassageId)
                && !context.AttemptAnswers.Any(answer => answer.AttemptId == attempt.Id
                    && answer.QuestionId == mapping.QuestionId && answer.IsCorrect == true)));

        // Read the count and candidates in one statement so concurrent completions cannot split them.
        return context.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(_ => new LessonDashboardProgressDto(completed.Count(), starters.FirstOrDefault(), mappings.ToList()))
            .SingleAsync(cancellationToken);
    }

    public async Task<PagedResult<LessonSummaryDto>> ListPublishedLessonsAsync(
        Guid userId,
        DateTimeOffset cutoff,
        QuestionType? questionType,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        IQueryable<Lesson> lessons = PublishedLessons();
        IQueryable<LessonProgress> completed = CompletedBy(userId, cutoff);

        if (questionType is { } type)
        {
            lessons = lessons.Where(lesson => lesson.QuestionType == type);
        }

        int totalCount = await lessons.CountAsync(cancellationToken);

        List<LessonSummaryDto> items = await InCatalogOrder(lessons)
            .Skip(page.Skip)
            .Take(page.PageSize)
            .Select(lesson => new LessonSummaryDto(lesson.Id, lesson.Title, lesson.QuestionType, lesson.SortOrder)
            {
                Photo = context.MediaImages.Where(image => image.Id == lesson.PhotoId)
                    .Select(image => new ContentPhotoDto(image.Id, "/api/lessons/" + lesson.Id + "/photo", image.ContentType, image.SizeBytes))
                    .SingleOrDefault(),
                CompletedAt = completed.Where(progress => progress.LessonId == lesson.Id)
                    .Select(progress => (DateTimeOffset?)progress.CompletedAt).SingleOrDefault(),
            })
            .ToListAsync(cancellationToken);

        return PagedResult<LessonSummaryDto>.Create(items, page, totalCount);
    }

    public async Task<IReadOnlyList<LessonDashboardMappingDto>> GetQuestionRecommendationMappingsAsync(
        Guid userId, DateTimeOffset cutoff, IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken) =>
        await RecommendationMappings(CompletedBy(userId, cutoff), Enum.GetValues<QuestionType>())
            .Where(mapping => mapping.QuestionId.HasValue && questionIds.Contains(mapping.QuestionId.Value))
            .ToListAsync(cancellationToken);

    public async Task<LessonDto?> GetPublishedLessonAsync(
        Guid userId, Guid lessonId, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        IQueryable<LessonProgress> completed = CompletedBy(userId, cutoff);
        var practice = ParaphraseExerciseContent.EligibleForLesson(context, lessonId);
        var header = await PublishedLessons()
            .Where(lesson => lesson.Id == lessonId)
            .Select(lesson => new
            {
                lesson.Id,
                lesson.Title,
                lesson.Body,
                lesson.QuestionType,
                lesson.SortOrder,
                Photo = context.MediaImages.Where(image => image.Id == lesson.PhotoId)
                    .Select(image => new ContentPhotoDto(image.Id, "/api/lessons/" + lesson.Id + "/photo", image.ContentType, image.SizeBytes))
                    .SingleOrDefault(),
                HasPracticeExercises = practice.Any(),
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
            .Select(example => new LessonExampleDto(example.EvidenceSentence, example.Paraphrase, example.SortOrder, example.Id))
            .ToListAsync(cancellationToken);

        return new LessonDto(
            header.Id,
            header.Title,
            header.Body,
            header.QuestionType,
            header.SortOrder,
            examples,
            header.CompletedAt)
        {
            HasPracticeExercises = header.HasPracticeExercises,
            Photo = header.Photo,
        };
    }

    public async Task<IReadOnlyDictionary<Guid, Guid>> GetQuestionLessonIdsAsync(
        IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken) =>
        await (from question in context.Questions.AsNoTracking()
               join lesson in PublishedLessons() on question.LessonId equals lesson.Id
               where questionIds.Contains(question.Id) && question.Type == lesson.QuestionType
               select new { question.Id, LessonId = lesson.Id })
            .ToDictionaryAsync(row => row.Id, row => row.LessonId, cancellationToken);

    private IQueryable<LessonDashboardMappingDto> RecommendationMappings(
        IQueryable<LessonProgress> completed, QuestionType[] types) =>
        from question in context.Questions.AsNoTracking()
        join lesson in PublishedLessons() on question.LessonId equals lesson.Id
        where types.Contains(question.Type) && lesson.QuestionType == question.Type
        orderby lesson.SortOrder, lesson.Title, lesson.Id, question.Id
        select new LessonDashboardMappingDto(question.Type, lesson.Id, lesson.Title, null,
            completed.Where(progress => progress.LessonId == lesson.Id)
                .Select(progress => (DateTimeOffset?)progress.CompletedAt).SingleOrDefault()) { QuestionId = question.Id };

    private IQueryable<LessonProgress> CompletedBy(Guid userId, DateTimeOffset cutoff) =>
        context.LessonProgressEntries.AsNoTracking()
            .Where(progress => progress.UserId == userId && progress.CompletedAt <= cutoff);

    private IQueryable<Lesson> PublishedLessons() =>
        context.Lessons.AsNoTracking().Where(lesson => lesson.Status == LessonStatus.Published);

    private static IOrderedQueryable<Lesson> InCatalogOrder(IQueryable<Lesson> lessons) =>
        lessons.OrderBy(lesson => lesson.SortOrder).ThenBy(lesson => lesson.Title).ThenBy(lesson => lesson.Id);
}
