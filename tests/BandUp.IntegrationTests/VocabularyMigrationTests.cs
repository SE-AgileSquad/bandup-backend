using BandUp.Domain.Identity;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class VocabularyMigrationTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Legacy_Case_Variants_Merge_Into_The_Oldest_Card_While_Keeping_The_Latest_Review_Schedule()
    {
        string database = $"vocab_migration_{Guid.NewGuid():N}";
        await using (NpgsqlConnection admin = new(environment.MigratedConnectionString))
        {
            await admin.OpenAsync();
            await using NpgsqlCommand create = new($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        string connectionString = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString) { Database = database }.ConnectionString;
        await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(connectionString);
        string[] migrations = db.Database.GetMigrations().ToArray();
        int index = Array.FindIndex(migrations, name => name.EndsWith("_AddVocabularyReviewHistory", StringComparison.Ordinal));
        index.ShouldBeGreaterThan(0);
        IMigrator migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[index - 1]);
        DateTimeOffset now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        User owner = User.Create($"{Guid.NewGuid():N}@example.test", "Owner", "test-hash", now.AddDays(-20));
        User other = User.Create($"{Guid.NewGuid():N}@example.test", "Other", "test-hash", now.AddDays(-20));
        // Insert historical columns only; the current User model includes later migrations.
        foreach (User user in new[] { owner, other })
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO identity.users (id, email, display_name, password_hash, role, is_active, created_at)
                VALUES ({user.Id}, {user.Email}, {user.DisplayName}, {user.PasswordHash}, 'User', true, {user.CreatedAt})
                """);
        }
        VocabCard original = VocabCard.Create(owner.Id, "Laid off", "Original context", now.AddDays(-10));
        VocabCard duplicate = VocabCard.Create(owner.Id, "LAID OFF", "Duplicate context", now.AddDays(-8));
        VocabCard foreign = VocabCard.Create(other.Id, "laid off", "Other context", now.AddDays(-10));
        foreach (VocabCard card in new[] { original, duplicate, foreign })
        {
            // Use the pre-migration columns; the current model includes the new nullable field.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO vocabulary.vocab_cards (id, user_id, word, context_sentence, created_at)
                VALUES ({card.Id}, {card.UserId}, {card.Word}, {card.ContextSentence}, {card.CreatedAt})
                """);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE vocabulary.vocab_cards SET word = ' LAID OFF ' WHERE id = {duplicate.Id}");
        ReviewItem oldReview = ReviewItem.ScheduleVocabulary(original, new DateOnly(2026, 11, 20));
        ReviewItem latestReview = ReviewItem.ScheduleVocabulary(duplicate, new DateOnly(2026, 11, 20));
        latestReview.RecordReview(true, now.AddDays(-3));
        latestReview.RecordReview(true, now.AddDays(-1));
        db.ReviewItems.AddRange(oldReview, latestReview, ReviewItem.ScheduleVocabulary(foreign, new DateOnly(2026, 11, 20)));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await migrator.MigrateAsync();
        VocabCard retained = await db.VocabCards.SingleAsync(card => card.UserId == owner.Id);
        retained.Id.ShouldBe(original.Id);
        retained.Word.ShouldBe(original.Word);
        retained.Paraphrase.ShouldBeNull();
        retained.ContextSentence.ShouldBe(original.ContextSentence);
        ReviewItem schedule = await db.ReviewItems.SingleAsync(item => item.UserId == owner.Id);
        schedule.Id.ShouldBe(oldReview.Id);
        schedule.LeitnerBox.ShouldBe(latestReview.LeitnerBox);
        schedule.StreakCorrect.ShouldBe(latestReview.StreakCorrect);
        schedule.DueDate.ShouldBe(latestReview.DueDate);
        schedule.LastReviewedAt.ShouldBe(latestReview.LastReviewedAt);
        (await db.VocabCards.SingleAsync(card => card.UserId == owner.Id && card.Word == "LAID OFF")).Id.ShouldBe(original.Id);
        (await db.VocabCards.SingleAsync(card => card.UserId == other.Id)).Id.ShouldBe(foreign.Id);
        (await db.ReviewEvents.CountAsync()).ShouldBe(0);
        (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
    }
}
