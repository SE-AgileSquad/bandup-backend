using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;
using FluentValidation;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record StartListeningAttemptCommand(Guid AttemptId) : ICommand<ListeningAttemptStateDto>;

public sealed class StartListeningAttemptValidator : AbstractValidator<StartListeningAttemptCommand>
{
    public StartListeningAttemptValidator() => RuleFor(command => command.AttemptId).NotEmpty().OverridePropertyName("attemptId");
}

public sealed class StartListeningAttemptHandler(
    ICurrentUser currentUser, TimeProvider clock, ListeningAttemptTimingOptions timing,
    IListeningAttemptStore? attempts = null, IListeningContentReader? content = null)
    : ICommandHandler<StartListeningAttemptCommand, ListeningAttemptStateDto>
{
    public async Task<Result<ListeningAttemptStateDto>> HandleAsync(
        StartListeningAttemptCommand command, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.Unauthorized());
        }
        if (attempts is null || content is null)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptsUnavailable());
        }

        var attempt = await attempts.GetOwnedForUpdateAsync(userId, command.AttemptId, cancellationToken);
        if (attempt is null || attempt.UserId != userId)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptNotFound());
        }
        if (attempt.Status == ListeningAttemptStatus.Submitted)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptClosed());
        }

        bool starting = attempt.Status == ListeningAttemptStatus.Ready;
        var recording = starting
            ? await content.GetPublishedForStartAsync(attempt.RecordingVersionId, cancellationToken)
            : await content.GetVersionAsync(attempt.RecordingVersionId, cancellationToken);

        if (starting && (recording is null || recording.Status != ListeningRecordingStatus.Published))
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.RecordingUnavailable());
        }
        if (recording is null || !ListeningAttemptContent.Matches(recording, attempt))
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.ContentUnavailable());
        }

        DateTimeOffset now = clock.GetUtcNow();
        attempt.Start(now, timing.FinalAnswerSeconds);
        return Result<ListeningAttemptStateDto>.Success(ListeningAttemptStateDto.From(attempt, recording, now));
    }
}
