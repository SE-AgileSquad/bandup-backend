using BandUp.Application.Common;
using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

public interface IListeningAttemptStore
{
    /// <summary>Serializes concurrent preparation for the same owner and recording version.</summary>
    Task AcquirePreparationLockAsync(Guid userId, Guid versionId, CancellationToken cancellationToken);

    Task<Guid?> FindOpenIdAsync(Guid userId, Guid versionId, CancellationToken cancellationToken);

    Task<ListeningAttempt?> GetOwnedAsync(Guid userId, Guid attemptId, CancellationToken cancellationToken);

    /// <summary>Locks and reads the owner-scoped attempt with all answers in the command transaction.</summary>
    Task<ListeningAttempt?> GetOwnedForUpdateAsync(Guid userId, Guid attemptId, CancellationToken cancellationToken);

    Task AddAsync(ListeningAttempt attempt, CancellationToken cancellationToken);

    /// <summary>Returns owned attempts, newest preparation first, without loading answers or content.</summary>
    Task<PagedResult<ListeningAttemptHistoryItemDto>> ListOwnedAsync(
        Guid userId, PageRequest page, Guid? recordingVersionId, DateTimeOffset now, CancellationToken cancellationToken);
}
