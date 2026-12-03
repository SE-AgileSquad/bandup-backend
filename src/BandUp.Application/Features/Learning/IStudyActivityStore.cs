using BandUp.Domain.Learning;

namespace BandUp.Application.Features.Learning;

public sealed record StudyActivitySpan(DateTimeOffset Start, DateTimeOffset End);

public interface IStudyActivityStore
{
    Task<bool> LockActiveLearnerAsync(Guid userId, CancellationToken cancellationToken);
    Task<StudyActivityHeartbeat?> FindLatestAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken);
    void Add(StudyActivityHeartbeat heartbeat);

    /// <summary>Returns the union of the learner's credited intervals visible at the cutoff.</summary>
    Task<IReadOnlyList<StudyActivitySpan>> ReadSpansAsync(
        Guid userId, DateTimeOffset weekStartUtc, DateTimeOffset cutoff, CancellationToken cancellationToken);
}
