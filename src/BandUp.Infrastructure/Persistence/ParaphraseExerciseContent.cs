using BandUp.Application.Features.Vocabulary.Admin;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal static class ParaphraseExerciseContent
{
    public static IQueryable<ReviewItem> DueReviews(BandUpDbContext context, Guid owner, DateOnly today) =>
        from review in context.ReviewItems.AsNoTracking()
        join pair in Eligible(context) on review.ParaphrasePairId equals (Guid?)pair.Id
        where review.UserId == owner && review.ItemType == ReviewItemType.Paraphrase && review.DueDate <= today
        select review;

    public static IQueryable<ParaphrasePair> EligibleForLesson(BandUpDbContext context, Guid lessonId) =>
        Eligible(context).Where(pair => pair.LessonId == lessonId);

    public static IQueryable<ParaphrasePair> Eligible(BandUpDbContext context) =>
        context.ParaphrasePairs.AsNoTracking().Where(pair =>
            pair.Status == ParaphrasePairStatus.Approved && pair.TrainerApprovedAt != null
            && pair.TrainerWithdrawnAt == null && pair.DistractorOne != null && pair.DistractorTwo != null
            && pair.ExerciseExplanation != null
            && (pair.QuestionId == null || context.Questions.Any(question => question.Id == pair.QuestionId
                && question.Status == QuestionStatus.Published && context.Passages.Any(passage =>
                    passage.Id == question.PassageId && passage.Status == PassageStatus.Published)))
            && (pair.LessonId == null || context.Lessons.Any(lesson =>
                lesson.Id == pair.LessonId && lesson.Status == LessonStatus.Published)));

    public static async Task<ParaphraseExerciseLinks> LockLinksAsync(
        BandUpDbContext context, Guid? questionId, Guid? lessonId, CancellationToken cancellationToken)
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
}
