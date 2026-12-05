using BandUp.Application.Common;
using BandUp.Application.Features.Learning.Admin;
using BandUp.Application.Features.Media.Admin;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfAdminLessonStore(BandUpDbContext context) : IAdminLessonStore
{
    public async Task<Lesson?> LoadForUpdateAsync(Guid id, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM learning.lessons WHERE id = {id} FOR UPDATE", cancellationToken);
        return await context.Lessons
            .Include(lesson => lesson.Examples)
            .SingleOrDefaultAsync(lesson => lesson.Id == id, cancellationToken);
    }

    public Task AddAsync(Lesson lesson, CancellationToken cancellationToken) =>
        context.Lessons.AddAsync(lesson, cancellationToken).AsTask();

    public Task<bool> HasQuestionReferencesAsync(Guid lessonId, CancellationToken cancellationToken) =>
        context.Questions.AnyAsync(question => question.LessonId == lessonId, cancellationToken);

    public async Task<bool> TryDeleteLessonAsync(Guid id, CancellationToken cancellationToken)
    {
        // Retired global configuration must not block removal of an otherwise unused lesson.
        await context.LessonMaps.Where(map => map.LessonId == id).ExecuteDeleteAsync(cancellationToken);
        return await EfStoreOperations.TryDeleteAsync(context.Lessons.Where(lesson => lesson.Id == id), cancellationToken);
    }

    public Task<bool> TryDeleteExampleAsync(Guid lessonId, Guid exampleId, CancellationToken cancellationToken) =>
        EfStoreOperations.TryDeleteAsync(
            context.LessonExamples.Where(example => example.LessonId == lessonId && example.Id == exampleId),
            cancellationToken);

    public Task<PagedResult<LessonSummary>> ListAsync(
        PageRequest page, LessonStatus? status, string? search, QuestionType? questionType, CancellationToken cancellationToken)
    {
        IQueryable<Lesson> lessons = context.Lessons.AsNoTracking();
        if (status.HasValue)
        {
            lessons = lessons.Where(lesson => lesson.Status == status.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            string term = search.ToLowerInvariant();
            lessons = lessons.Where(lesson => lesson.Title.ToLower().Contains(term));
        }

        if (questionType.HasValue)
        {
            lessons = lessons.Where(lesson => lesson.QuestionType == questionType.Value);
        }

        return EfStoreOperations.ReadPageAsync(
            lessons.OrderBy(lesson => lesson.SortOrder).ThenBy(lesson => lesson.Title).ThenBy(lesson => lesson.Id)
                .Select(lesson => new LessonSummary(
                    lesson.Id, lesson.Title, lesson.QuestionType, lesson.SortOrder, lesson.Status,
                    lesson.Examples.Count,
                    context.MediaImages.Where(image => image.Id == lesson.PhotoId)
                        .Select(image => new PhotoDetails(image.Id, "/api/admin/lessons/" + lesson.Id + "/photo", image.ContentType, image.SizeBytes))
                        .SingleOrDefault())),
            page, cancellationToken);
    }

    public async Task<LessonDetails?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        Lesson? lesson = await context.Lessons.AsNoTracking().Include(item => item.Examples)
            .Where(item => item.Id == id)
            .SingleOrDefaultAsync(cancellationToken);

        return lesson is null ? null : new LessonDetails(
            lesson.Id, lesson.Title, lesson.Body, lesson.QuestionType, lesson.SortOrder, lesson.Status,
            lesson.Examples.OrderBy(example => example.SortOrder).ThenBy(example => example.Id)
                .Select(example => new LessonExampleDetails(
                    example.Id, example.EvidenceSentence, example.Paraphrase, example.SortOrder)).ToArray(),
            lesson.Status == LessonStatus.Draft && !await HasQuestionReferencesAsync(id, cancellationToken),
            LessonPublicationReadiness.FromIssues(lesson.GetPublicationIssues()),
            await context.MediaImages.Where(image => image.Id == lesson.PhotoId)
                .Select(image => new PhotoDetails(image.Id, "/api/admin/lessons/" + lesson.Id + "/photo", image.ContentType, image.SizeBytes))
                .SingleOrDefaultAsync(cancellationToken));
    }

    public Task<LessonExampleDetails?> GetExampleAsync(
        Guid lessonId, Guid exampleId, CancellationToken cancellationToken) =>
        context.LessonExamples.AsNoTracking()
            .Where(example => example.LessonId == lessonId && example.Id == exampleId)
            .Select(example => new LessonExampleDetails(
                example.Id, example.EvidenceSentence, example.Paraphrase, example.SortOrder))
            .SingleOrDefaultAsync(cancellationToken);
}
