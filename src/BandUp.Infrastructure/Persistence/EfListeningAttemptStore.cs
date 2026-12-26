using BandUp.Application.Common;
using BandUp.Application.Features.Listening.Learner;
using BandUp.Domain.Listening;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

public sealed class EfListeningAttemptStore(BandUpDbContext context) : IListeningAttemptStore
{
    public async Task AcquirePreparationLockAsync(Guid userId, Guid versionId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        string key = $"listening:prepare:{userId:N}:{versionId:N}";
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    public Task<Guid?> FindOpenIdAsync(Guid userId, Guid versionId, CancellationToken cancellationToken) =>
        context.ListeningAttempts.AsNoTracking()
            .Where(attempt => attempt.UserId == userId && attempt.RecordingVersionId == versionId &&
                (attempt.Status == ListeningAttemptStatus.Ready || attempt.Status == ListeningAttemptStatus.InProgress))
            .Select(attempt => (Guid?)attempt.Id).SingleOrDefaultAsync(cancellationToken);

    public Task<ListeningAttempt?> GetOwnedAsync(Guid userId, Guid attemptId, CancellationToken cancellationToken) =>
        context.ListeningAttempts.AsNoTracking().AsSingleQuery().Include(attempt => attempt.Answers)
            .SingleOrDefaultAsync(attempt => attempt.Id == attemptId && attempt.UserId == userId, cancellationToken);

    public async Task<ListeningAttempt?> GetOwnedForUpdateAsync(Guid userId, Guid attemptId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        // A separate read after acquiring the row lock sees answers committed by a concurrent writer.
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM listening.attempts WHERE id = {attemptId} AND user_id = {userId} FOR UPDATE", cancellationToken);
        return await context.ListeningAttempts.AsTracking().AsSingleQuery().Include(attempt => attempt.Answers)
            .SingleOrDefaultAsync(attempt => attempt.Id == attemptId && attempt.UserId == userId, cancellationToken);
    }

    public Task AddAsync(ListeningAttempt attempt, CancellationToken cancellationToken) =>
        context.ListeningAttempts.AddAsync(attempt, cancellationToken).AsTask();

    public async Task<PagedResult<ListeningAttemptHistoryItemDto>> ListOwnedAsync(
        Guid userId, PageRequest page, Guid? recordingVersionId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var query = context.ListeningAttempts.AsNoTracking().Where(attempt => attempt.UserId == userId);
        if (recordingVersionId is { } versionId)
        {
            query = query.Where(attempt => attempt.RecordingVersionId == versionId);
        }

        int total = await query.CountAsync(cancellationToken);
        long skip = (long)(page.Page - 1) * page.PageSize;
        if (skip >= total)
        {
            return PagedResult<ListeningAttemptHistoryItemDto>.Create([], page, total);
        }

        var items = await query.OrderByDescending(attempt => attempt.PreparedAt).ThenByDescending(attempt => attempt.Id)
            .Skip((int)skip).Take(page.PageSize)
            .Select(attempt => new ListeningAttemptHistoryItemDto(attempt.Id, attempt.RecordingId,
                attempt.RecordingVersionId, attempt.Title, attempt.Part, attempt.DurationMs, attempt.Status,
                attempt.PreparedAt, attempt.StartedAt, attempt.DeadlineAt, attempt.SubmittedAt,
                attempt.Status == ListeningAttemptStatus.InProgress && attempt.DeadlineAt <= now,
                attempt.Status == ListeningAttemptStatus.Submitted ? (int?)attempt.CorrectCount : null,
                ListeningAttempt.QuestionsPerPart, attempt.SubmissionReason,
                attempt.Answers.Count(answer => answer.SelectedOptionId != null || answer.Text != null)))
            .ToListAsync(cancellationToken);
        return PagedResult<ListeningAttemptHistoryItemDto>.Create(items, page, total);
    }

    private void RequireTransaction()
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Listening attempt locks require an active database transaction.");
        }
    }
}
