using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Media.Admin;
using BandUp.Domain.Media;
using FluentValidation;

namespace BandUp.Application.Features.Identity.Profile;

public interface IProfilePhotoStore
{
    Task<MediaImage?> GetAsync(Guid userId, CancellationToken ct);
}

public static class ProfilePhoto
{
    public const string Url = "/api/profile/photo";
    public static PhotoDetails Details(MediaImage image) => new(image.Id, Url, image.ContentType, image.SizeBytes);
}
public sealed record UploadProfilePhotoCommand(byte[] Bytes) : ICommand<PhotoDetails>;
public sealed record DeleteProfilePhotoCommand : ICommand<bool>;
public sealed record GetProfilePhotoQuery : IQuery<PhotoDownload>;

public sealed class UploadProfilePhotoValidator : AbstractValidator<UploadProfilePhotoCommand>
{
    public UploadProfilePhotoValidator() => RuleFor(command => command.Bytes)
        .Must(bytes => ImageFileInfo.Inspect(bytes) is not null)
        .WithMessage("Upload a JPEG, PNG or WebP up to 5 MB, 10000 pixels per side and 24 megapixels.")
        .OverridePropertyName("file");
}

public sealed class UploadProfilePhotoHandler(ICurrentUser actor, IUserRepository users, IAdminPhotoStore reservations,
    IImageStorage storage, TimeProvider clock) : ICommandHandler<UploadProfilePhotoCommand, PhotoDetails>
{
    public async Task<Result<PhotoDetails>> HandleAsync(UploadProfilePhotoCommand command, CancellationToken ct)
    {
        if (!actor.IsAuthenticated || actor.UserId is not { } id)
        { return Result<PhotoDetails>.Failure(Error.Unauthorized("Sign in to update your photo.")); }
        var owner = await users.GetByIdAsync(id, ct);
        if (owner is null || !owner.IsActive)
        { return Result<PhotoDetails>.Failure(Error.Unauthorized("Sign in to update your photo.")); }
        // Reserve before locking the user: the separately committed reservation has an uploader
        // FK to this same user, so taking FOR UPDATE first would block its own reservation.
        var info = ImageFileInfo.Inspect(command.Bytes)!;
        var image = await reservations.ReserveAsync(info, command.Bytes.Length, id, clock.GetUtcNow(), ct);
        try
        {
            using var stream = new MemoryStream(command.Bytes, writable: false);
            await storage.UploadAsync(image.StorageKey, stream, image.Format, ct);
        }
        catch (ImageStorageException)
        { return Result<PhotoDetails>.Failure(new Error("IMAGE_STORAGE_UNAVAILABLE", "The photo could not be uploaded. Try again.", ErrorType.Unavailable)); }
        owner = await users.FindForUpdateAsync(id, ct);
        if (owner is null || !owner.IsActive)
        { return Result<PhotoDetails>.Failure(Error.Unauthorized("Sign in to update your photo.")); }
        owner.SetPhoto(image.Id);
        return Result<PhotoDetails>.Success(ProfilePhoto.Details(image));
    }
}

public sealed class DeleteProfilePhotoHandler(ICurrentUser actor, IUserRepository users) : ICommandHandler<DeleteProfilePhotoCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteProfilePhotoCommand command, CancellationToken ct)
    {
        if (!actor.IsAuthenticated || actor.UserId is not { } id)
        { return Result<bool>.Failure(Error.Unauthorized("Sign in to update your photo.")); }
        var owner = await users.FindForUpdateAsync(id, ct);
        if (owner is null || !owner.IsActive)
        { return Result<bool>.Failure(Error.Unauthorized("Sign in to update your photo.")); }
        owner.SetPhoto(null);
        return Result<bool>.Success(true);
    }
}

public sealed class GetProfilePhotoHandler(ICurrentUser actor, IProfilePhotoStore photos, IImageStorage storage)
    : IQueryHandler<GetProfilePhotoQuery, PhotoDownload>
{
    public async Task<Result<PhotoDownload>> HandleAsync(GetProfilePhotoQuery query, CancellationToken ct)
    {
        if (!actor.IsAuthenticated || actor.UserId is not { } id)
        { return Result<PhotoDownload>.Failure(Error.Unauthorized("Sign in to access your photo.")); }
        var image = await photos.GetAsync(id, ct);
        if (image is null) { return Result<PhotoDownload>.Failure(Error.NotFound("Photo not found.")); }
        try { return Result<PhotoDownload>.Success(new(await storage.DownloadAsync(image.StorageKey, image.Format, ct), image.ContentType)); }
        catch (ImageStorageException)
        { return Result<PhotoDownload>.Failure(new Error("IMAGE_STORAGE_UNAVAILABLE", "The photo could not be loaded. Try again.", ErrorType.Unavailable)); }
    }
}
