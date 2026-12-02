using BandUp.Application.Abstractions;
using BandUp.Application.Common;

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
                settings.RequestTimeout, settings.MaxAttempts))
        {
            return Result<WritingProcessingClaim>.Failure(Error.Conflict("Submission is not claimable."));
        }
        mutationWriter.AuthorizeLifecycleChange(submission);
        return Result<WritingProcessingClaim>.Success(new(submission));
    }
}
