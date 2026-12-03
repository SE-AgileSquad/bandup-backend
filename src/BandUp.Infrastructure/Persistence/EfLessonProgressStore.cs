using BandUp.Application.Features.Learning;
using BandUp.Domain.Learning;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal sealed class EfLessonProgressStore(BandUpDbContext context) : ILessonProgressStore
{
    public async Task<DateTimeOffset?> CompletePublishedLessonAsync(
        LessonProgress completion, CancellationToken cancellationToken)
    {
        // A shared lock keeps the lesson published until commit while other learners can complete it.
        List<Guid> published = await context.Database.SqlQuery<Guid>($"""
            SELECT id FROM learning.lessons WHERE id = {completion.LessonId}
                AND status = {nameof(LessonStatus.Published)}
            FOR SHARE
            """).ToListAsync(cancellationToken);
        if (published.Count == 0)
        {
            return null;
        }

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO learning.lesson_progress (id, user_id, lesson_id, completed_at)
            VALUES ({completion.Id}, {completion.UserId}, {completion.LessonId}, {completion.CompletedAt})
            ON CONFLICT (user_id, lesson_id) DO NOTHING
            """, cancellationToken);

        // A new statement sees the winner of a concurrent insert and returns the stored precision.
        return await context.LessonProgressEntries.AsNoTracking()
            .Where(progress => progress.UserId == completion.UserId && progress.LessonId == completion.LessonId)
            .Select(progress => progress.CompletedAt)
            .SingleAsync(cancellationToken);
    }
}
