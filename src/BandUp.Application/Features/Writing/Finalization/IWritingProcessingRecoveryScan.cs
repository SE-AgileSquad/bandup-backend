namespace BandUp.Application.Features.Writing.Finalization;

public sealed record WritingProcessingRecoveryCandidate(Guid SubmissionId, DateTimeOffset DueAt);

public interface IWritingProcessingRecoveryScan
{
    Task<IReadOnlyList<WritingProcessingRecoveryCandidate>> ReadDueAsync(
        WritingProcessingRecoveryCandidate? after, int batchSize, CancellationToken ct);
}
