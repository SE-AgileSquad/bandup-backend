using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Media.Admin;
using BandUp.Domain.Media;

namespace BandUp.Application.Features.Media.Learner;

public sealed record ContentPhotoDto(Guid Id, string Url, string ContentType, long SizeBytes);

public interface ILearnerPhotoStore
{
    Task<MediaImage?> GetPublishedAsync(PhotoOwner owner, Guid id, CancellationToken cancellationToken);
}

public sealed record GetLearnerPhotoQuery(PhotoOwner Owner, Guid Id) : IQuery<PhotoDownload>;

public sealed class GetLearnerPhotoHandler(ILearnerPhotoStore store, IImageStorage storage, ICurrentUser actor)
    : IQueryHandler<GetLearnerPhotoQuery, PhotoDownload>
{
    public async Task<Result<PhotoDownload>> HandleAsync(GetLearnerPhotoQuery query, CancellationToken ct)
    {
        if (!actor.IsAuthenticated || actor.UserId is null)
        {
            return Result<PhotoDownload>.Failure(Error.Unauthorized("Sign in to access this photo."));
        }
        var image = await store.GetPublishedAsync(query.Owner, query.Id, ct);
        if (image is null) { return Result<PhotoDownload>.Failure(Error.NotFound("Photo not found.")); }
        try
        {
            return Result<PhotoDownload>.Success(new(await storage.DownloadAsync(image.StorageKey, image.Format, ct), image.ContentType));
        }
        catch (ImageStorageException)
        {
            return Result<PhotoDownload>.Failure(new Error("IMAGE_STORAGE_UNAVAILABLE", "The image could not be loaded. Try again.", ErrorType.Unavailable));
        }
    }
}
