using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record GetListeningAttemptQuery(Guid AttemptId) : IQuery<ListeningAttemptStateDto>;

public sealed class GetListeningAttemptHandler(
    ICurrentUser currentUser, TimeProvider clock,
    IListeningAttemptStore? attempts = null, IListeningContentReader? content = null)
    : IQueryHandler<GetListeningAttemptQuery, ListeningAttemptStateDto>
{
    public async Task<Result<ListeningAttemptStateDto>> HandleAsync(
        GetListeningAttemptQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.Unauthorized());
        }
        if (attempts is null || content is null)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptsUnavailable());
        }

        var attempt = await attempts.GetOwnedAsync(userId, query.AttemptId, cancellationToken);
        if (attempt is null || attempt.UserId != userId)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptNotFound());
        }

        var recording = await content.GetVersionAsync(attempt.RecordingVersionId, cancellationToken);
        if (recording is null || !ListeningAttemptContent.Matches(recording, attempt))
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.ContentUnavailable());
        }
        if (attempt.Status == ListeningAttemptStatus.Ready && recording.Status != ListeningRecordingStatus.Published)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.RecordingUnavailable());
        }

        return Result<ListeningAttemptStateDto>.Success(ListeningAttemptStateDto.From(attempt, recording, clock.GetUtcNow()));
    }
}
