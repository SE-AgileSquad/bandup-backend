using BandUp.Application.Features.Learning;
using BandUp.Domain.Learning;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal sealed class EfStudyActivityStore(BandUpDbContext context) : IStudyActivityStore
{
    public async Task<bool> LockActiveLearnerAsync(Guid userId, CancellationToken cancellationToken)
    {
        List<Guid> rows = await context.Database.SqlQuery<Guid>($"""
            SELECT id FROM identity.users WHERE id = {userId} AND is_active FOR NO KEY UPDATE
            """).ToListAsync(cancellationToken);
        return rows.Count == 1;
    }

    public Task<StudyActivityHeartbeat?> FindLatestAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken) =>
        context.Set<StudyActivityHeartbeat>().AsNoTracking()
            .Where(item => item.UserId == userId && item.SessionId == sessionId)
            .OrderByDescending(item => item.Sequence)
            .FirstOrDefaultAsync(cancellationToken);

    public void Add(StudyActivityHeartbeat heartbeat) => context.Add(heartbeat);

    public async Task<IReadOnlyList<StudyActivitySpan>> ReadSpansAsync(
        Guid userId, DateTimeOffset weekStartUtc, DateTimeOffset cutoff, CancellationToken cancellationToken) =>
        await context.Database.SqlQuery<StudyActivitySpan>($"""
            SELECT lower(span) AS "Start", upper(span) AS "End"
            FROM (
                SELECT range_agg(tstzrange(GREATEST(active_from, {weekStartUtc}), observed_at, '[)')) AS covered
                FROM learning.study_activity_heartbeats
                WHERE user_id = {userId} AND active_from IS NOT NULL
                    AND observed_at > {weekStartUtc} AND observed_at <= {cutoff}
            ) AS activity
            CROSS JOIN LATERAL unnest(activity.covered) AS spans(span)
            ORDER BY lower(span)
            """).ToListAsync(cancellationToken);
}
