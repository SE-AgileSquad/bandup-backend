using BandUp.Application.Features.Writing.Finalization;
using BandUp.Application.Features.Writing.Publishing;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal sealed class EfWritingExpirationScan(BandUpDbContext context, TimeProvider clock)
    : IWritingExpirationScan, IWritingProcessingRecoveryScan
{
    public async Task<IReadOnlyList<WritingExpirationCandidate>> ReadDueAsync(
        WritingExpirationCandidate? after, int batchSize, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var deadline = after?.QueueDeadline ?? DateTimeOffset.MinValue;
        var id = after?.SubmissionId ?? Guid.Empty;
        // Unlike lease selection, expiration deliberately ignores all publication metadata and takes no lock.
        return await context.Database.SqlQuery<WritingExpirationCandidate>($"""
            SELECT id AS "SubmissionId", queue_deadline AS "QueueDeadline"
            FROM writing.writing_submissions
            WHERE status = 'Queued' AND queue_deadline <= {now}
                AND (queue_deadline, id) > ({deadline}, {id})
            ORDER BY queue_deadline, id
            LIMIT {batchSize}
            """).ToListAsync(ct);
    }

    async Task<IReadOnlyList<WritingProcessingRecoveryCandidate>> IWritingProcessingRecoveryScan.ReadDueAsync(
        WritingProcessingRecoveryCandidate? after, int batchSize, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        var now = clock.GetUtcNow();
        var dueAt = after?.DueAt ?? DateTimeOffset.MinValue;
        var id = after?.SubmissionId ?? Guid.Empty;
        // Candidate reads take no locks. Claim and settlement recheck these rows under lock.
        return await context.Database.SqlQuery<WritingProcessingRecoveryCandidate>($"""
            SELECT id AS "SubmissionId", due_at AS "DueAt"
            FROM (
                SELECT id, processing_lease_expires_at AS due_at
                FROM writing.writing_submissions
                WHERE status = 'Processing' AND processing_lease_expires_at <= {now}
                    AND (processing_lease_expires_at, id) > ({dueAt}, {id})
                UNION ALL
                SELECT id, next_processing_attempt_at AS due_at
                FROM writing.writing_submissions
                WHERE status = 'Processing' AND next_processing_attempt_at <= {now}
                    AND (next_processing_attempt_at, id) > ({dueAt}, {id})
                UNION ALL
                SELECT id, started_at AS due_at
                FROM writing.writing_submissions
                WHERE status = 'Processing' AND processing_deadline IS NULL AND started_at <= {now}
                    AND (started_at, id) > ({dueAt}, {id})
            ) candidates
            ORDER BY due_at, id
            LIMIT {batchSize}
            """).ToListAsync(ct);
    }
}
