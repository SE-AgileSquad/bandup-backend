using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Common;
using BandUp.Domain.Listening;
namespace BandUp.Application.Features.Listening.Admin;

public sealed record UploadListeningAudioCommand(Guid VersionId, byte[] Bytes) : ICommand<ListeningAudioMetadata>;
public sealed record RetryListeningAudioCommand(Guid VersionId, Guid AudioAssetId) : ICommand<ListeningAudioMetadata>;
public sealed record GetAdminListeningAudioQuery(Guid VersionId) : IQuery<ListeningAudioMetadata>;
public static class ListeningAudioFile
{
    public const long MaxRequestBytes = ListeningAttempt.MaxAudioSizeBytes + 1024 * 1024;
    public static string? Inspect(byte[]? bytes)
    {
        if (bytes is null || bytes.LongLength is < 12 or > ListeningAttempt.MaxAudioSizeBytes)
        {
            return null;
        }

        if (bytes.AsSpan(0, 3).SequenceEqual("ID3"u8) || (bytes[0] == 0xff && (bytes[1] & 0xe6) == 0xe2))
        {
            return "mp3";
        }

        if (bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8))
        {
            return "m4a";
        }

        return null;
    }
}
public sealed class ListeningAudioAdminHandler(IAdminListeningStore store, IListeningAudioStorage storage, ICurrentUser actor, TimeProvider clock)
    : ICommandHandler<UploadListeningAudioCommand, ListeningAudioMetadata>, ICommandHandler<RetryListeningAudioCommand, ListeningAudioMetadata>,
      IQueryHandler<GetAdminListeningAudioQuery, ListeningAudioMetadata>
{
    public async Task<Result<ListeningAudioMetadata>> HandleAsync(UploadListeningAudioCommand c, CancellationToken ct)
    {
        if (!actor.IsAuthenticated || actor.UserId is not { } user)
        {
            return Result<ListeningAudioMetadata>.Failure(Error.Unauthorized("Sign in as an administrator."));
        }

        string? format = ListeningAudioFile.Inspect(c.Bytes);
        if (format is null)
        {
            return Result<ListeningAudioMetadata>.Failure(ListeningAdminHandler.Invalid("file", "Upload an MP3 or M4A audio file up to 30,000,000 bytes."));
        }

        var row = await store.LockAsync(c.VersionId, ct);
        if (row is null)
        {
            return Result<ListeningAudioMetadata>.Failure(Error.NotFound("Recording not found."));
        }

        if (row.Status != "Draft")
        {
            return Result<ListeningAudioMetadata>.Failure(Error.Conflict("Only Draft audio may change."));
        }

        var asset = await store.ReserveAudioAsync(format, row.Id, user, clock.GetUtcNow(), ct);
        try
        {
            using var stream = new MemoryStream(c.Bytes, writable: false);
            var actual = await storage.UploadAsync(asset.StorageKey, format, stream, ct);
            asset.Ready(actual.Format, actual.SizeBytes, actual.DurationMs, clock.GetUtcNow());
            await store.PersistAudioAsync(asset, ct);
            row.SetAudio(asset.Id, clock.GetUtcNow());
        }
        catch (Exception exception) when (exception is ListeningStorageException or DomainException)
        {
            asset.Fail(clock.GetUtcNow()); await store.PersistAudioAsync(asset, ct);
            // Return the failed reservation so the editor can retry it. Keep the existing linked audio intact.
        }
        return Result<ListeningAudioMetadata>.Success(ListeningContentProjection.Audio(asset));
    }
    public async Task<Result<ListeningAudioMetadata>> HandleAsync(RetryListeningAudioCommand c, CancellationToken ct)
    {
        var row = await store.LockAsync(c.VersionId, ct);
        if (row is null)
        {
            return Result<ListeningAudioMetadata>.Failure(Error.NotFound("Recording not found."));
        }

        if (row.Status != "Draft")
        {
            return Result<ListeningAudioMetadata>.Failure(Error.Conflict("Only Draft audio may change."));
        }

        var asset = await store.AudioAsync(c.AudioAssetId, ct);
        if (asset is null || asset.OwnerVersionId != row.Id)
        {
            return Result<ListeningAudioMetadata>.Failure(Error.NotFound("Audio reservation not found for this version."));
        }

        if (asset.Status == "Ready" && row.AudioAssetId == asset.Id)
        {
            return Result<ListeningAudioMetadata>.Success(ListeningContentProjection.Audio(asset));
        }

        try
        {
            var actual = await storage.InspectAsync(asset.StorageKey, ct);
            asset.Ready(actual.Format, actual.SizeBytes, actual.DurationMs, clock.GetUtcNow());
            await store.PersistAudioAsync(asset, ct); row.SetAudio(asset.Id, clock.GetUtcNow());
        }
        catch (Exception exception) when (exception is ListeningStorageException or DomainException)
        { asset.Fail(clock.GetUtcNow()); await store.PersistAudioAsync(asset, ct); }
        return Result<ListeningAudioMetadata>.Success(ListeningContentProjection.Audio(asset));
    }
    public async Task<Result<ListeningAudioMetadata>> HandleAsync(GetAdminListeningAudioQuery q, CancellationToken ct)
    {
        var row = await store.GetAsync(q.VersionId, ct);
        var asset = row?.AudioAssetId is { } id ? await store.AudioAsync(id, ct) : null;
        return asset is null ? Result<ListeningAudioMetadata>.Failure(Error.NotFound("Audio not found."))
            : Result<ListeningAudioMetadata>.Success(ListeningContentProjection.Audio(asset));
    }
}
