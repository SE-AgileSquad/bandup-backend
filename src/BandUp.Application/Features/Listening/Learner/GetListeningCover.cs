using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Media.Admin;
namespace BandUp.Application.Features.Listening.Learner;

public sealed record GetListeningCoverQuery(Guid VersionId) : IQuery<PhotoDownload>;
public sealed class GetListeningCoverHandler(IListeningContentReader content, IAdminPhotoStore photos, IImageStorage storage)
    : IQueryHandler<GetListeningCoverQuery, PhotoDownload>
{
    public async Task<Result<PhotoDownload>> HandleAsync(GetListeningCoverQuery q, CancellationToken ct)
    {
        var recording = await content.GetPublishedAsync(q.VersionId, ct);
        if (recording is null || recording.CoverImageId is null)
        {
            return Result<PhotoDownload>.Failure(Error.NotFound("Published Listening cover not found."));
        }
        var image = await photos.GetAsync(PhotoOwner.Listening, q.VersionId, ct);
        if (image is null)
        {
            return Result<PhotoDownload>.Failure(Error.NotFound("Cover not found."));
        }
        try
        {
            return Result<PhotoDownload>.Success(new(await storage.DownloadAsync(image.StorageKey, image.Format, ct), image.ContentType));
        }
        catch (ImageStorageException)
        {
            return Result<PhotoDownload>.Failure(new Error("IMAGE_STORAGE_UNAVAILABLE", "The cover could not be loaded.", ErrorType.Unavailable));
        }
    }
}
