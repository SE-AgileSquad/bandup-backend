using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;
using FluentValidation;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record PrepareListeningAttemptCommand(Guid RecordingVersionId) : ICommand<PrepareListeningAttemptResult>;
public sealed record PrepareListeningAttemptResult(ListeningAttemptStateDto Attempt, bool Created);

public sealed class PrepareListeningAttemptValidator : AbstractValidator<PrepareListeningAttemptCommand>
{
    public PrepareListeningAttemptValidator() => RuleFor(command => command.RecordingVersionId)
        .NotEmpty().OverridePropertyName("recordingVersionId");
}

public sealed class PrepareListeningAttemptHandler(
    ICurrentUser currentUser, TimeProvider clock,
    IListeningAttemptStore? attempts = null, IListeningContentReader? content = null)
    : ICommandHandler<PrepareListeningAttemptCommand, PrepareListeningAttemptResult>
{
    public async Task<Result<PrepareListeningAttemptResult>> HandleAsync(
        PrepareListeningAttemptCommand command, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<PrepareListeningAttemptResult>.Failure(ListeningErrors.Unauthorized());
        }
        if (attempts is null || content is null)
        {
            return Result<PrepareListeningAttemptResult>.Failure(ListeningErrors.AttemptsUnavailable());
        }

        await attempts.AcquirePreparationLockAsync(userId, command.RecordingVersionId, cancellationToken);
        Guid? openId = await attempts.FindOpenIdAsync(userId, command.RecordingVersionId, cancellationToken);
        ListeningAttempt? existing = openId is { } id
            ? await attempts.GetOwnedForUpdateAsync(userId, id, cancellationToken)
            : null;
        if (existing is not null && (existing.UserId != userId || existing.RecordingVersionId != command.RecordingVersionId))
        {
            return Result<PrepareListeningAttemptResult>.Failure(ListeningErrors.AttemptNotFound());
        }

        if (existing is { Status: ListeningAttemptStatus.InProgress })
        {
            // A started attempt continues using the exact version, even after archival.
            var retained = await content.GetVersionAsync(existing.RecordingVersionId, cancellationToken);
            if (retained is null || !ListeningAttemptContent.Matches(retained, existing))
            {
                return Result<PrepareListeningAttemptResult>.Failure(ListeningErrors.ContentUnavailable());
            }
            var now = clock.GetUtcNow();
            if (existing.IsExpired(now))
            {
                ListeningSubmission.Complete(existing, retained, now);
            }
            return Prepared(existing, retained, created: false);
        }

        var published = await content.GetPublishedForStartAsync(command.RecordingVersionId, cancellationToken);
        if (published is null || published.Status != ListeningRecordingStatus.Published)
        {
            return Result<PrepareListeningAttemptResult>.Failure(ListeningErrors.RecordingUnavailable());
        }
        if (!ListeningAttemptContent.IsUsable(published, command.RecordingVersionId))
        {
            return Result<PrepareListeningAttemptResult>.Failure(ListeningErrors.ContentUnavailable());
        }

        if (existing is { Status: ListeningAttemptStatus.Ready })
        {
            return ListeningAttemptContent.Matches(published, existing)
                ? Prepared(existing, published, created: false)
                : Result<PrepareListeningAttemptResult>.Failure(ListeningErrors.ContentUnavailable());
        }

        var attempt = ListeningAttempt.Prepare(userId, published.RecordingId, published.RecordingVersionId,
            published.Title, published.Part, published.Audio.AudioAssetId, published.Audio.DurationMs, clock.GetUtcNow());
        await attempts.AddAsync(attempt, cancellationToken);
        return Prepared(attempt, published, created: true);
    }

    private Result<PrepareListeningAttemptResult> Prepared(
        ListeningAttempt attempt, ListeningRecordingDefinition recording, bool created) =>
        Result<PrepareListeningAttemptResult>.Success(new(ListeningAttemptStateDto.From(attempt, recording, clock.GetUtcNow()), created));
}
