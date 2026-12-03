using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Learning;
using FluentValidation;

namespace BandUp.Application.Features.Learning;

public sealed record RecordStudyActivityCommand(Guid SessionId, int Sequence, StudyArea? Area) : ICommand<bool>;

public sealed class RecordStudyActivityValidator : AbstractValidator<RecordStudyActivityCommand>
{
    public RecordStudyActivityValidator()
    {
        RuleFor(command => command.SessionId).NotEmpty().OverridePropertyName("sessionId");
        RuleFor(command => command.Sequence).GreaterThan(0).OverridePropertyName("sequence");
        RuleFor(command => command.Area).NotNull().IsInEnum().OverridePropertyName("area");
    }
}

public sealed class RecordStudyActivityHandler(ICurrentUser currentUser, IStudyActivityStore store, TimeProvider clock)
    : ICommandHandler<RecordStudyActivityCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(RecordStudyActivityCommand command, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty
            || !await store.LockActiveLearnerAsync(userId, cancellationToken))
        {
            return Result<bool>.Failure(Error.Unauthorized("Sign in to record study activity."));
        }

        StudyActivityHeartbeat? latest = await store.FindLatestAsync(userId, command.SessionId, cancellationToken);
        if (latest is not null && latest.Area != command.Area)
        {
            return Result<bool>.Failure(Error.Conflict("A study session must use the same area."));
        }

        DateTimeOffset now = clock.GetUtcNow();
        if (latest is null || (command.Sequence > latest.Sequence && now > latest.ObservedAt))
        {
            store.Add(StudyActivityHeartbeat.Observe(userId, command.SessionId, command.Sequence,
                command.Area!.Value, now, latest));
        }

        return Result<bool>.Success(true);
    }
}
