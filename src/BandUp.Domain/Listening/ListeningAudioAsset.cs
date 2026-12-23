using BandUp.Domain.Common;
namespace BandUp.Domain.Listening;

public sealed class ListeningAudioAsset : Entity
{
    private ListeningAudioAsset() { }
    public Guid OwnerVersionId { get; private set; }
    public string StorageKey { get; private set; } = "";
    public string Format { get; private set; } = "";
    public string ContentType { get; private set; } = "";
    public long SizeBytes { get; private set; }
    public int DurationMs { get; private set; }
    public string Status { get; private set; } = "Processing";
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public Guid UploadedBy { get; private set; }
    public static ListeningAudioAsset Reserve(string format, Guid versionId, Guid actor, DateTimeOffset now)
    {
        if (format is not ("mp3" or "m4a") || versionId == Guid.Empty || actor == Guid.Empty)
        {
            throw new DomainException("An audio reservation requires a format, version and uploader.");
        }
        var asset = new ListeningAudioAsset { Format = format, OwnerVersionId = versionId, UploadedBy = actor, CreatedAt = now, UpdatedAt = now };
        asset.StorageKey = $"bandup/listening/{asset.Id:N}";
        return asset;
    }
    public void Ready(string format, long size, int duration, DateTimeOffset now)
    {
        if (format is not ("mp3" or "m4a") || size is <= 0 or > ListeningAttempt.MaxAudioSizeBytes || duration is <= 0 or > ListeningAttempt.MaxAudioDurationMs)
        {
            throw new DomainException("Audio must be MP3/M4A, at most 30 MB and 15 minutes.");
        }

        Format = format; ContentType = format == "mp3" ? "audio/mpeg" : "audio/mp4";
        SizeBytes = size; DurationMs = duration; Status = "Ready"; UpdatedAt = now;
    }
    public void Fail(DateTimeOffset now) { Status = "Failed"; UpdatedAt = now; }
}
