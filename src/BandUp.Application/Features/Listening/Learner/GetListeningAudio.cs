using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record GetListeningAudioQuery(Guid AttemptId, bool MetadataOnly) : IQuery<ListeningAudioAccess>;

/// <summary>Access to precisely the asset that was authorized for an attempt.</summary>
public sealed class ListeningAudioAccess
{
    private readonly IListeningAudioReader? _reader;
    private readonly Guid _audioAssetId;

    internal ListeningAudioAccess(ListeningAudioMetadata metadata, IListeningAudioReader? reader)
    {
        _reader = reader;
        _audioAssetId = metadata.AudioAssetId;
        ContentType = metadata.ContentType;
        SizeBytes = metadata.SizeBytes;
    }

    public string ContentType { get; }
    public long SizeBytes { get; }

    public async Task<Result<Stream>> OpenReadAsync(long offset, long length, CancellationToken cancellationToken)
    {
        if (_reader is null || offset < 0 || length <= 0 || offset >= SizeBytes || length > SizeBytes - offset)
        {
            throw new InvalidOperationException("Only an authorized range of this Listening audio can be opened.");
        }

        try
        {
            var stream = await _reader.OpenReadAsync(_audioAssetId, offset, length, cancellationToken);
            if (!stream.CanRead)
            {
                await stream.DisposeAsync();
                return Result<Stream>.Failure(ListeningErrors.AudioUnavailable());
            }

            return Result<Stream>.Success(stream);
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException)
        {
            return Result<Stream>.Failure(ListeningErrors.AudioUnavailable());
        }
    }
}

public sealed class GetListeningAudioHandler(
    ICurrentUser currentUser, TimeProvider clock, IListeningAttemptStore? attempts = null,
    IListeningAudioReader? audio = null, IListeningContentReader? content = null)
    : IQueryHandler<GetListeningAudioQuery, ListeningAudioAccess>
{
    public async Task<Result<ListeningAudioAccess>> HandleAsync(GetListeningAudioQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<ListeningAudioAccess>.Failure(ListeningErrors.Unauthorized());
        }
        if (attempts is null)
        {
            return Result<ListeningAudioAccess>.Failure(ListeningErrors.AttemptsUnavailable());
        }

        var attempt = await attempts.GetOwnedAsync(userId, query.AttemptId, cancellationToken);
        if (attempt is null || attempt.UserId != userId)
        {
            return Result<ListeningAudioAccess>.Failure(ListeningErrors.AttemptNotFound());
        }

        if (attempt.Status == ListeningAttemptStatus.Ready)
        {
            if (!query.MetadataOnly)
            {
                return Result<ListeningAudioAccess>.Failure(ListeningErrors.AttemptNotStarted());
            }

            if (content is null)
            {
                return Result<ListeningAudioAccess>.Failure(ListeningErrors.ContentUnavailable());
            }
            var published = await content.GetPublishedAsync(attempt.RecordingVersionId, cancellationToken);
            if (published is null || published.Status != ListeningRecordingStatus.Published)
            {
                return Result<ListeningAudioAccess>.Failure(ListeningErrors.RecordingUnavailable());
            }
            if (!ListeningAttemptContent.Matches(published, attempt))
            {
                return Result<ListeningAudioAccess>.Failure(ListeningErrors.ContentUnavailable());
            }
        }

        if (!query.MetadataOnly && attempt.IsExpired(clock.GetUtcNow()))
        {
            return Result<ListeningAudioAccess>.Failure(ListeningErrors.AttemptExpired());
        }
        if (audio is null)
        {
            return Result<ListeningAudioAccess>.Failure(ListeningErrors.AudioUnavailable());
        }

        ListeningAudioMetadata? metadata;
        try
        {
            metadata = await audio.GetMetadataAsync(attempt.AudioAssetId, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException)
        {
            return Result<ListeningAudioAccess>.Failure(ListeningErrors.AudioUnavailable());
        }

        string? contentType = metadata?.ContentType?.ToLowerInvariant();
        if (metadata is null || metadata.AudioAssetId != attempt.AudioAssetId || metadata.DurationMs != attempt.DurationMs ||
            metadata.Status != ListeningAudioStatus.Ready || metadata.SizeBytes is <= 0 or > ListeningAttempt.MaxAudioSizeBytes ||
            contentType is not ("audio/mpeg" or "audio/mp4" or "audio/x-m4a" or "audio/m4a"))
        {
            return Result<ListeningAudioAccess>.Failure(ListeningErrors.AudioUnavailable());
        }
        if (!query.MetadataOnly && attempt.IsExpired(clock.GetUtcNow()))
        {
            return Result<ListeningAudioAccess>.Failure(ListeningErrors.AttemptExpired());
        }

        return Result<ListeningAudioAccess>.Success(new(metadata with { ContentType = contentType }, query.MetadataOnly ? null : audio));
    }
}
