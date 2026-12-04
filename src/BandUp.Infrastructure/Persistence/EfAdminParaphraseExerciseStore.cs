using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.Admin;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal sealed class EfAdminParaphraseExerciseStore(BandUpDbContext context) : IAdminParaphraseExerciseStore
{
    public Task<PagedResult<ParaphraseExerciseDetails>> ListAsync(
        PageRequest page, ParaphrasePairStatus? status, CancellationToken cancellationToken)
    {
        IQueryable<ParaphrasePair> pairs = context.ParaphrasePairs.AsNoTracking();
        if (status.HasValue)
        {
            pairs = pairs.Where(pair => pair.Status == status.Value);
        }

        return EfStoreOperations.ReadPageAsync(Project(pairs.OrderByDescending(pair => pair.Id)), page, cancellationToken);
    }

    public Task<ParaphraseExerciseDetails?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        Project(context.ParaphrasePairs.AsNoTracking().Where(pair => pair.Id == id)).SingleOrDefaultAsync(cancellationToken);

    public async Task<ParaphrasePair?> LoadForUpdateAsync(Guid id, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM vocabulary.paraphrase_pairs WHERE id = {id} FOR NO KEY UPDATE", cancellationToken);
        return await context.ParaphrasePairs.SingleOrDefaultAsync(pair => pair.Id == id, cancellationToken);
    }

    public async Task<ParaphraseExerciseLinks> LockLinksAsync(
        Guid? questionId, Guid? lessonId, CancellationToken cancellationToken)
    {
        bool? questionPublished = null;
        if (questionId is { } question)
        {
            // Passage publication and archival also take a lock on the passage.
            var status = await context.Database.SqlQuery<bool?>($"""
                SELECT (q.status = {nameof(QuestionStatus.Published)} AND p.status = {nameof(PassageStatus.Published)}) AS "Value"
                FROM content.passages p
                JOIN content.questions q ON q.passage_id = p.id
                WHERE q.id = {question}
                FOR SHARE OF p, q
                """).ToListAsync(cancellationToken);
            questionPublished = status.SingleOrDefault();
        }

        bool? lessonPublished = null;
        if (lessonId is { } lesson)
        {
            var status = await context.Database.SqlQuery<bool?>($"""
                SELECT (status = {nameof(LessonStatus.Published)}) AS "Value"
                FROM learning.lessons WHERE id = {lesson}
                FOR SHARE
                """).ToListAsync(cancellationToken);
            lessonPublished = status.SingleOrDefault();
        }

        return new(questionPublished, lessonPublished);
    }

    public void Add(ParaphrasePair pair) => context.ParaphrasePairs.Add(pair);

    private IQueryable<ParaphraseExerciseDetails> Project(IQueryable<ParaphrasePair> pairs) =>
        pairs.Select(pair => new ParaphraseExerciseDetails(
            pair.Id, pair.SourceSentence, pair.EquivalentSentence, pair.DistractorOne, pair.DistractorTwo,
            pair.ExerciseExplanation, pair.QuestionId, pair.LessonId, pair.Status, pair.CreatedBy,
            pair.TrainerApprovedBy, pair.TrainerApprovedAt, pair.TrainerWithdrawnBy, pair.TrainerWithdrawnAt,
            pair.Status == ParaphrasePairStatus.Approved && pair.TrainerApprovedAt != null
                && pair.TrainerWithdrawnAt == null && pair.DistractorOne != null && pair.DistractorTwo != null
                && pair.ExerciseExplanation != null
                && (pair.QuestionId == null || context.Questions.Any(question => question.Id == pair.QuestionId
                    && question.Status == QuestionStatus.Published && context.Passages.Any(passage =>
                        passage.Id == question.PassageId && passage.Status == PassageStatus.Published)))
                && (pair.LessonId == null || context.Lessons.Any(lesson =>
                    lesson.Id == pair.LessonId && lesson.Status == LessonStatus.Published))));
}
