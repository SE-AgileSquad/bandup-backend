namespace BandUp.Application.Features.Listening;

public interface IListeningAudioReader
{
    Task<ListeningAudioMetadata?> GetMetadataAsync(
        Guid audioAssetId, CancellationToken cancellationToken);

    /// <summary>Returns the requested byte range of a ready asset. The caller disposes the stream.</summary>
    Task<Stream> OpenReadAsync(
        Guid audioAssetId, long byteOffset, long byteLength,
        CancellationToken cancellationToken);
}
