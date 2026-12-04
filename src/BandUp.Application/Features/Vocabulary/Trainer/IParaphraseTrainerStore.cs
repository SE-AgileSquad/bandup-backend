using BandUp.Domain.Exams;
using BandUp.Domain.Vocabulary;

namespace BandUp.Application.Features.Vocabulary.Trainer;

public sealed record TrainerCandidate(Guid PairId, DateOnly? ReviewDueDate);
public sealed record TrainerContent(ParaphrasePair Pair, bool Eligible, DateOnly? ReviewDueDate);

public interface IParaphraseTrainerStore
{
    Task<Attempt?> FindGradedAttemptAsync(Guid userId, Guid attemptId, CancellationToken ct);
    Task<IReadOnlyList<TrainerCandidate>> SelectDueAsync(Guid userId, DateOnly today, CancellationToken ct);
    Task<IReadOnlyList<TrainerCandidate>> SelectContextualAsync(
        Guid userId, Guid[] questionIds, Guid[] lessonIds, CancellationToken ct);
    Task<IReadOnlyList<TrainerCandidate>?> SelectLessonAsync(Guid userId, Guid lessonId, CancellationToken ct);
    Task<IReadOnlyList<TrainerCandidate>> SelectGeneralAsync(Guid userId, CancellationToken ct);
    Task<(ParaphraseTrainerSession Session, IReadOnlyDictionary<Guid, TrainerContent> Content)?> RecoverSessionAsync(
        Guid userId, Guid sessionId, CancellationToken ct);
    Task<ParaphraseTrainerSession?> LockSessionAsync(Guid userId, Guid sessionId, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, TrainerContent>> ReadContentAsync(Guid userId, Guid[] pairIds, CancellationToken ct);
    Task<ParaphrasePair?> LockEligiblePairAsync(Guid pairId, CancellationToken ct);
    Task<ReviewItem?> LockReviewAsync(Guid userId, Guid pairId, CancellationToken ct);
    void AddSession(ParaphraseTrainerSession session);
    void AddReview(ReviewItem review);
    void AddReviewEvent(ReviewEvent completion);
}
