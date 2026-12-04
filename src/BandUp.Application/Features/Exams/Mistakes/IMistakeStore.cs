using BandUp.Application.Common;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams.Mistakes;

public sealed record MistakeRetryKey(
    ScoringKey Scoring, string? Explanation, string? EvidenceSentence, string? UnspecifiedPart);

public interface IMistakeStore
{
    Task<int> CountNeedingPracticeAsync(Guid owner, CancellationToken cancellationToken);
    Task<PagedResult<MistakeItem>> ListAsync(Guid owner, ListMistakesQuery query, CancellationToken cancellationToken);
    Task<MistakeDetail?> FindAsync(Guid owner, Guid attemptId, Guid questionId, CancellationToken cancellationToken);
    Task<MistakeRetryKey?> FindKeyAsync(Guid owner, Guid attemptId, Guid questionId, CancellationToken cancellationToken);
    Task LockRetryAsync(Guid attemptId, Guid questionId, CancellationToken cancellationToken);
    Task<MistakeRetry?> FindRetryAsync(Guid attemptId, Guid questionId, string idempotencyKey, CancellationToken cancellationToken);
    Task<MistakePracticeProgress> ReadProgressAsync(
        Guid owner, Guid attemptId, Guid questionId, CancellationToken cancellationToken);
    void Add(MistakeRetry retry);
}
