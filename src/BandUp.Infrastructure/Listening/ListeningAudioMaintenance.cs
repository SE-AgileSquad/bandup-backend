using BandUp.Application.Features.Listening.Admin;
using BandUp.Domain.Common;
using BandUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
namespace BandUp.Infrastructure.Listening;

public sealed class ListeningAudioMaintenance(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ListeningAudioMaintenance> logger)
{
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        Guid[] ids;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            var stale = clock.GetUtcNow().AddMinutes(-5); var orphan = clock.GetUtcNow().AddDays(-1);
            ids = await db.ListeningAudioAssets.AsNoTracking().Where(a => (a.Status == "Processing" && a.UpdatedAt < stale)
                || (a.CreatedAt < orphan && !db.ListeningRecordings.Any(r => r.AudioAssetId == a.Id) && !db.ListeningAttempts.Any(t => t.AudioAssetId == a.Id)))
                .OrderBy(a => a.CreatedAt).Take(20).Select(a => a.Id).ToArrayAsync(ct);
        }
        int deleted = 0;
        foreach (var id in ids)
        {
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<IListeningAudioStorage>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var asset = await db.ListeningAudioAssets.FromSqlInterpolated($"SELECT * FROM listening.audio_assets WHERE id = {id} FOR UPDATE SKIP LOCKED").SingleOrDefaultAsync(ct);
            if (asset is null)
            {
                continue;
            }

            if (asset.CreatedAt < clock.GetUtcNow().AddDays(-1)
                && !await db.ListeningRecordings.AnyAsync(r => r.AudioAssetId == id, ct) && !await db.ListeningAttempts.AnyAsync(t => t.AudioAssetId == id, ct))
            {
                try { await storage.DeleteAsync(asset.StorageKey, ct); db.ListeningAudioAssets.Remove(asset); deleted++; }
                catch (ListeningStorageException) { logger.LogWarning("Listening audio cleanup deferred for {AssetId}", id); continue; }
            }
            else if (asset.Status == "Processing" && asset.UpdatedAt < clock.GetUtcNow().AddMinutes(-5))
            {
                try { var info = await storage.InspectAsync(asset.StorageKey, ct); asset.Ready(info.Format, info.SizeBytes, info.DurationMs, clock.GetUtcNow()); }
                catch (Exception ex) when (ex is ListeningStorageException or DomainException) { asset.Fail(clock.GetUtcNow()); }
            }
            await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        }
        return deleted;
    }
}
internal sealed class ListeningAudioMaintenanceWorker(ListeningAudioMaintenance maintenance, ILogger<ListeningAudioMaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await maintenance.SweepAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception) { logger.LogWarning("Listening audio maintenance will retry on the next pass."); }
        }
    }
}
