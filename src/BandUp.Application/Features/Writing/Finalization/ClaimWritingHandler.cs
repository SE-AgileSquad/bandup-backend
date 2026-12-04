using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Writing;

namespace BandUp.Application.Features.Writing.Finalization;

/// <summary>A claim owns only the submission lock. It never acquires a financial lock.</summary>
internal sealed class ClaimWritingHandler(IWritingSubmissionStore store, IWritingMutationWriter mutationWriter,
    TimeProvider clock, WritingProcessingOptions settings) : ICommandHandler<ClaimWriting, WritingProcessingClaim>
{
    public async Task<Result<WritingProcessingClaim>> HandleAsync(ClaimWriting command, CancellationToken ct)
    {
        var submission = await store.LockSubmissionAsync(command.SubmissionId, ct);
        if (submission is null)
        {
            return Result<WritingProcessingClaim>.Failure(Error.NotFound("Writing submission not found."));
        }
        var now = clock.GetUtcNow();
        var persistedNow = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        if (!submission.TryStartProcessing(persistedNow, settings.TotalDeadline, settings.LeaseDuration,
                settings.RequiredAttemptBudget, settings.MaxAttempts))
        {
            // These codes describe the row read under lock and can guide the delivery disposition.
            var error = submission.Status switch
            {
                WritingEvaluationStatus.Processing or WritingEvaluationStatus.Succeeded or WritingEvaluationStatus.Failed =>
                    new Error(WritingExecutionErrors.AlreadyDurable, "Submission is already recoverable or terminal.", ErrorType.Conflict),
                WritingEvaluationStatus.Queued when now >= submission.QueueDeadline =>
                    new Error(WritingExecutionErrors.QueueDeadlineElapsed, "Submission queue deadline elapsed.", ErrorType.Conflict),
                _ => Error.Conflict("Submission is not claimable.")
            };
            return Result<WritingProcessingClaim>.Failure(error);
        }
        mutationWriter.AuthorizeLifecycleChange(submission);
        return Result<WritingProcessingClaim>.Success(new(submission));
    }
}
