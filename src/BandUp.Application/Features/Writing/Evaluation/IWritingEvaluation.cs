namespace BandUp.Application.Features.Writing.Evaluation;

public enum WritingDeliveryOutcome
{
    Durable,
    Deferred
}

public interface IWritingEvaluation
{
    Task<WritingDeliveryOutcome> EvaluateAsync(Guid submissionId, CancellationToken ct);

    // Settles exhausted work and returns true only for a candidate that may still be claimed.
    Task<bool> RecoverOrCheckAttemptAsync(Guid submissionId, CancellationToken ct);
}
