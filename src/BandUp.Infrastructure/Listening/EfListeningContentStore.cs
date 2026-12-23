using BandUp.Application.Common;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Admin;
using BandUp.Domain.Listening;
using BandUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
namespace BandUp.Infrastructure.Listening;

public sealed class EfListeningContentStore(BandUpDbContext db, IServiceScopeFactory scopes)
    : IAdminListeningStore, IListeningContentReader, IListeningAudioReader
{
    private IQueryable<ListeningRecording> Details(bool tracking) => (tracking ? db.ListeningRecordings.AsTracking() : db.ListeningRecordings.AsNoTracking())
        .Include(r => r.Questions).Include(r => r.Transcript).AsSplitQuery();
    public Task<ListeningRecording?> GetAsync(Guid versionId, CancellationToken ct) => Details(false).SingleOrDefaultAsync(r => r.Id == versionId, ct);
    public async Task<ListeningRecording?> LockAsync(Guid versionId, CancellationToken ct)
    {
        var identity = await db.ListeningRecordings.AsNoTracking().Where(r => r.Id == versionId).Select(r => (Guid?)r.RecordingId).SingleOrDefaultAsync(ct);
        if (identity is null)
        {
            return null;
        }

        await LockRecording(identity.Value, ct);
        return await Details(true).SingleOrDefaultAsync(r => r.Id == versionId, ct);
    }
    private Task LockRecording(Guid id, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Listening publication locks require an active transaction.");
        }

        string key = $"listening:recording:{id:N}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }
    public async Task<IReadOnlyList<ListeningRecording>> VersionsForUpdateAsync(Guid recordingId, CancellationToken ct)
    { await LockRecording(recordingId, ct); return await db.ListeningRecordings.Where(r => r.RecordingId == recordingId).ToArrayAsync(ct); }
    public void Add(ListeningRecording row) => db.ListeningRecordings.Add(row);
    public void Remove(ListeningRecording row) => db.ListeningRecordings.Remove(row);
    public void RemoveQuestion(ListeningContentQuestion row) => db.ListeningContentQuestions.Remove(row);
    public void ReplaceTranscript(ListeningRecording row, IReadOnlyList<ListeningContentSegment> segments)
    {
        foreach (var old in row.Transcript.ToArray())
        {
            var replacement = segments.SingleOrDefault(s => s.Id == old.Id);
            if (replacement is null) { row.Transcript.Remove(old); db.ListeningTranscriptSegments.Remove(old); }
            else
            {
                old.Edit(replacement.Order, replacement.Text, replacement.StartMs, replacement.EndMs);
            }
        }
        foreach (var segment in segments)
        {
            if (row.Transcript.All(s => s.Id != segment.Id))
            {
                row.Transcript.Add(segment);
            }
        }
    }
    public Task<bool> CoverExistsAsync(Guid id, CancellationToken ct) => db.MediaImages.AnyAsync(i => i.Id == id, ct);
    public Task<ListeningAudioAsset?> AudioAsync(Guid id, CancellationToken ct) => db.ListeningAudioAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
    public async Task<ListeningAudioAsset> ReserveAudioAsync(string format, Guid versionId, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var reservation = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        var asset = ListeningAudioAsset.Reserve(format, versionId, actor, now);
        reservation.ListeningAudioAssets.Add(asset); await reservation.SaveChangesAsync(ct); return asset;
    }
    public async Task PersistAudioAsync(ListeningAudioAsset asset, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope(); var state = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        state.ListeningAudioAssets.Update(asset); await state.SaveChangesAsync(ct);
    }
    public async Task<PagedResult<AdminListeningSummary>> ListAsync(PageRequest page, string? search, string? status, int? part, CancellationToken ct)
    {
        var query = db.ListeningRecordings.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(r => r.Title.ToLower().Contains(search.Trim().ToLower()));
        }

        if (status is not null)
        {
            query = query.Where(r => r.Status == status);
        }

        if (part is not null)
        {
            query = query.Where(r => r.Part == part);
        }

        int count = await query.CountAsync(ct); long offset = (long)(page.Page - 1) * page.PageSize;
        if (offset >= count)
        {
            return PagedResult<AdminListeningSummary>.Create([], page, count);
        }

        var items = await query.OrderByDescending(r => r.UpdatedAt).ThenBy(r => r.Id).Skip((int)offset).Take(page.PageSize)
            .Select(r => new AdminListeningSummary(r.RecordingId, r.Id, r.Version, r.Title, r.Part, r.Status, r.Questions.Count,
                db.ListeningAudioAssets.Where(a => a.Id == r.AudioAssetId).Select(a => (int?)a.DurationMs).SingleOrDefault(), r.UpdatedAt)).ToListAsync(ct);
        return PagedResult<AdminListeningSummary>.Create(items, page, count);
    }
    public async Task<PagedResult<ListeningRecordingSummary>> ListPublishedAsync(PageRequest page, int? part, CancellationToken ct)
    {
        var query = db.ListeningRecordings.AsNoTracking().Where(r => r.Status == "Published");
        if (part is not null)
        {
            query = query.Where(r => r.Part == part);
        }

        int count = await query.CountAsync(ct); long offset = (long)(page.Page - 1) * page.PageSize;
        if (offset >= count)
        {
            return PagedResult<ListeningRecordingSummary>.Create([], page, count);
        }

        var items = await query.OrderByDescending(r => r.PublishedAt).ThenBy(r => r.Id).Skip((int)offset).Take(page.PageSize)
            .Select(r => new ListeningRecordingSummary(r.RecordingId, r.Id, r.Title, r.Part, r.CoverImageId,
                db.ListeningAudioAssets.Where(a => a.Id == r.AudioAssetId).Select(a => a.DurationMs).Single(), r.Questions.Count)).ToListAsync(ct);
        return PagedResult<ListeningRecordingSummary>.Create(items, page, count);
    }
    public async Task<ListeningRecordingDefinition?> GetPublishedAsync(Guid versionId, CancellationToken ct)
    { var row = await GetAsync(versionId, ct); return row?.Status == "Published" ? await Define(row, ct) : null; }
    public async Task<ListeningRecordingDefinition?> GetPublishedForStartAsync(Guid versionId, CancellationToken ct)
    { var row = await LockAsync(versionId, ct); return row?.Status == "Published" ? await Define(row, ct) : null; }
    public async Task<ListeningRecordingDefinition?> GetVersionAsync(Guid versionId, CancellationToken ct)
    { var row = await GetAsync(versionId, ct); return row?.Status is "Published" or "Archived" ? await Define(row, ct) : null; }
    private async Task<ListeningRecordingDefinition?> Define(ListeningRecording row, CancellationToken ct)
    { var audio = row.AudioAssetId is { } id ? await AudioAsync(id, ct) : null; return audio?.Status == "Ready" ? ListeningContentProjection.Definition(row, audio) : null; }
    public async Task<ListeningAudioMetadata?> GetMetadataAsync(Guid audioAssetId, CancellationToken ct)
    { var audio = await AudioAsync(audioAssetId, ct); return audio is null ? null : ListeningContentProjection.Audio(audio); }
    public async Task<Stream> OpenReadAsync(Guid audioAssetId, long byteOffset, long byteLength, CancellationToken ct)
    {
        var audio = await AudioAsync(audioAssetId, ct);
        if (audio?.Status != "Ready" || byteOffset < 0 || byteLength <= 0 || byteOffset >= audio.SizeBytes || byteLength > audio.SizeBytes - byteOffset)
        {
            throw new ListeningStorageException("Audio is unavailable.");
        }

        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IListeningAudioStorage>().OpenReadAsync(audio.StorageKey, audio.Format, byteOffset, byteLength, ct);
    }
}
