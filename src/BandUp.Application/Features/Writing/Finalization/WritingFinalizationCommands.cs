using BandUp.Application.Abstractions;
using BandUp.Domain.Writing;

namespace BandUp.Application.Features.Writing.Finalization;

internal sealed record ClaimWriting(Guid SubmissionId) : ICommand<WritingProcessingClaim>;
internal sealed record CompleteWriting(Guid SubmissionId, Guid LeaseId, WritingFeedback Feedback) : ICommand<bool>;
internal sealed record FailWriting(Guid SubmissionId, Guid LeaseId) : ICommand<bool>;
internal sealed record RetryWriting(Guid SubmissionId, Guid LeaseId, TimeSpan? ProviderDelay = null) : ICommand<bool>;
internal sealed record RecoverWriting(Guid SubmissionId) : ICommand<bool>;
public sealed record ExpireWriting(Guid SubmissionId) : ICommand<bool>;

internal static class WritingExecutionErrors
{
    public const string AlreadyDurable = "WRITING_ALREADY_DURABLE";
    public const string QueueDeadlineElapsed = "WRITING_QUEUE_DEADLINE_ELAPSED";
    public const string RecoveryAttemptAvailable = "WRITING_RECOVERY_ATTEMPT_AVAILABLE";
}

// Keep essay content out of the default object string representation.
internal sealed class WritingProcessingClaim(WritingSubmission submission)
{
    public Guid SubmissionId { get; } = submission.Id;
    public Guid LeaseId { get; } = submission.ProcessingLeaseId!.Value;
    public int Attempt { get; } = submission.ProcessingAttempts;
    public DateTimeOffset LeaseExpiresAt { get; } = submission.ProcessingLeaseExpiresAt!.Value;
    public DateTimeOffset Deadline { get; } = submission.ProcessingDeadline!.Value;
    public WritingPromptSnapshot Prompt { get; } = submission.PromptSnapshot;
    public string EssayText { get; } = submission.EssayText;
}
