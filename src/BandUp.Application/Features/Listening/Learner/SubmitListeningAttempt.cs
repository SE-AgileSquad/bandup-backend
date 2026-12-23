using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;
using FluentValidation;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record SubmitListeningAttemptCommand(Guid AttemptId) : ICommand<ListeningResultDto>;

public sealed class SubmitListeningAttemptValidator : AbstractValidator<SubmitListeningAttemptCommand>
{
    public SubmitListeningAttemptValidator() => RuleFor(command => command.AttemptId)
        .NotEmpty().OverridePropertyName("attemptId");
}

public sealed class SubmitListeningAttemptHandler(
    ICurrentUser currentUser, TimeProvider clock,
    IListeningAttemptStore? attempts = null, IListeningContentReader? content = null)
    : ICommandHandler<SubmitListeningAttemptCommand, ListeningResultDto>
{
    public async Task<Result<ListeningResultDto>> HandleAsync(
        SubmitListeningAttemptCommand command, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<ListeningResultDto>.Failure(ListeningErrors.Unauthorized());
        }
        if (attempts is null)
        {
            return Result<ListeningResultDto>.Failure(ListeningErrors.AttemptsUnavailable());
        }

        var attempt = await attempts.GetOwnedForUpdateAsync(userId, command.AttemptId, cancellationToken);
        if (attempt is null || attempt.UserId != userId)
        {
            return Result<ListeningResultDto>.Failure(ListeningErrors.AttemptNotFound());
        }
        if (attempt.Status == ListeningAttemptStatus.Submitted)
        {
            return Result<ListeningResultDto>.Success(await ListeningResultDto.FromStoredAsync(attempt, content, cancellationToken));
        }
        if (attempt.Status == ListeningAttemptStatus.Ready)
        {
            return Result<ListeningResultDto>.Failure(ListeningErrors.AttemptNotStarted());
        }

        var recording = content is null ? null : await content.GetVersionAsync(attempt.RecordingVersionId, cancellationToken);
        if (recording is null || !ListeningAttemptContent.Matches(recording, attempt))
        {
            return Result<ListeningResultDto>.Failure(ListeningErrors.ContentUnavailable());
        }

        ListeningSubmission.Complete(attempt, recording, clock.GetUtcNow());
        return Result<ListeningResultDto>.Success(ListeningResultDto.From(attempt));
    }
}
