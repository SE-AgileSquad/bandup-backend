using System.Data.Common;
using BandUp.Domain.Identity;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class VocabularyReadSnapshotTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task A_Completion_Between_Count_And_Preview_Does_Not_Split_The_Dashboard_Snapshot()
    {
        DateTimeOffset now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset weekStart = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
        User owner = User.Create($"{Guid.NewGuid():N}@example.test", "Snapshot owner", "test-hash", now.AddDays(-10));
        VocabCard card = VocabCard.Create(owner.Id, "snapshot", "A snapshot.", now.AddDays(-4));
        ReviewItem item = ReviewItem.ScheduleVocabulary(card, new DateOnly(2026, 11, 28));
        await using (BandUpDbContext seed = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            seed.AddRange(owner, card, item);
            await seed.SaveChangesAsync();
        }
        AfterDueCountInterceptor interceptor = new(async ct =>
        {
            await using BandUpDbContext writer = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
            ReviewItem review = await writer.ReviewItems.SingleAsync(row => row.Id == item.Id, ct);
            review.RecordReview(true, now);
            writer.ReviewEvents.Add(ReviewEvent.Create(review, true, "UTC", "concurrent-write"));
            await writer.SaveChangesAsync(ct);
        });
        DbContextOptions<BandUpDbContext> options = new DbContextOptionsBuilder<BandUpDbContext>()
            .UseNpgsql(environment.MigratedConnectionString).AddInterceptors(interceptor).Options;
        await using BandUpDbContext reader = new(options);
        EfVocabularyStore store = new(reader);
        var snapshot = await store.GetReviewsAsync(owner.Id, new DateOnly(2026, 12, 1), weekStart, now, 4, CancellationToken.None);
        interceptor.WasCalled.ShouldBeTrue();
        snapshot.DueCount.ShouldBe(1);
        snapshot.PreviewItems.Single().ReviewId.ShouldBe(item.Id);
        snapshot.ReviewedThisWeek.ShouldBe(0);
        var after = await store.GetReviewsAsync(owner.Id, new DateOnly(2026, 12, 1), weekStart, now, 4, CancellationToken.None);
        after.DueCount.ShouldBe(0);
        after.PreviewItems.ShouldBeEmpty();
        after.ReviewedThisWeek.ShouldBe(1);
    }

    private sealed class AfterDueCountInterceptor(Func<CancellationToken, Task> completeReview) : DbCommandInterceptor
    {
        public bool WasCalled { get; private set; }
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command,
            CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (!WasCalled && command.CommandText.Contains("count(", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("review_items", StringComparison.Ordinal))
            {
                WasCalled = true;
                await completeReview(cancellationToken);
            }
            return result;
        }
    }
}
