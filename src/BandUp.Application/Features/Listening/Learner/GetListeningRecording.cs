using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record GetListeningRecordingQuery(Guid RecordingVersionId) : IQuery<ListeningRecordingDto>;

public sealed class GetListeningRecordingHandler(
    ICurrentUser currentUser, IListeningContentReader? content = null)
    : IQueryHandler<GetListeningRecordingQuery, ListeningRecordingDto>
{
    public async Task<Result<ListeningRecordingDto>> HandleAsync(
        GetListeningRecordingQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<ListeningRecordingDto>.Failure(ListeningErrors.Unauthorized());
        }

        if (content is null)
        {
            return Result<ListeningRecordingDto>.Failure(ListeningErrors.ContentUnavailable());
        }

        var recording = await content.GetPublishedAsync(query.RecordingVersionId, cancellationToken);
        if (recording is null || recording.RecordingVersionId != query.RecordingVersionId ||
            recording.Status != ListeningRecordingStatus.Published)
        {
            return Result<ListeningRecordingDto>.Failure(ListeningErrors.RecordingNotFound());
        }

        if (!ListeningAttemptContent.IsUsable(recording, query.RecordingVersionId))
        {
            return Result<ListeningRecordingDto>.Failure(ListeningErrors.ContentUnavailable());
        }

        return Result<ListeningRecordingDto>.Success(ListeningRecordingDto.From(recording));
    }
}
