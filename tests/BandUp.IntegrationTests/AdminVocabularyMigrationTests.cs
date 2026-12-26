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
public sealed class AdminVocabularyMigrationTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Catalog_Migration_Preserves_Personal_Cards_Reviews_And_History_Without_Publishing_Them()
    {
        string database = $"admin_vocab_upgrade_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(environment.MigratedConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin))
        {
            await create.ExecuteNonQueryAsync();
        }
        try
        {
            string connectionString = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString)
            { Database = database }.ConnectionString;
            await using var db = BandUpTestEnvironment.CreateContext(connectionString);
            var migrations = db.Database.GetMigrations().ToArray();
            int index = Array.FindIndex(migrations, name => name.EndsWith("_AddAdminVocabularyCatalog", StringComparison.Ordinal));
            index.ShouldBeGreaterThan(0);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
            var user = User.Create($"{Guid.NewGuid():N}@example.test", "Existing learner", "hash", now);
            var card = VocabCard.Create(user.Id, "legacy expression", "Private learner context", now,
                meaning: "Existing meaning", paraphrase: "Existing paraphrase");
            var review = ReviewItem.ScheduleVocabulary(card, new DateOnly(2026, 12, 1));
            review.RecordReview(true, now);
            var completion = ReviewEvent.Create(review, true, "UTC", "existing-key");
            // Insert historical columns only; the current User model includes later migrations.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO identity.users (id, email, display_name, password_hash, role, is_active, created_at)
                VALUES ({user.Id}, {user.Email}, {user.DisplayName}, {user.PasswordHash}, 'User', true, {user.CreatedAt})
                """);
            // Seed only historical columns: the current EF model also knows newer additions.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO vocabulary.vocab_cards (id, user_id, word, context_sentence, meaning, paraphrase, created_at)
                VALUES ({card.Id}, {card.UserId}, {card.Word}, {card.ContextSentence}, {card.Meaning}, {card.Paraphrase}, {card.CreatedAt})
                """);
            db.ReviewItems.Add(review);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO vocabulary.review_events
                    (id, user_id, review_item_id, active_review_item_id, is_correct, reviewed_at_utc,
                     time_zone_id, idempotency_key, leitner_box, due_date, streak_correct)
                VALUES ({completion.Id}, {completion.UserId}, {completion.ReviewItemId}, {completion.ActiveReviewItemId},
                    {completion.IsCorrect}, {completion.ReviewedAtUtc}, {completion.TimeZoneId}, {completion.IdempotencyKey},
                    {completion.LeitnerBox}, {completion.DueDate}, {completion.StreakCorrect})
                """);
            db.ChangeTracker.Clear();
            await db.Database.MigrateAsync();
            (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
            db.Database.HasPendingModelChanges().ShouldBeFalse();
            (await db.VocabularyWords.CountAsync()).ShouldBe(0);
            (await db.QuestionVocabulary.CountAsync()).ShouldBe(0);
            var retained = await db.VocabCards.SingleAsync();
            retained.UserId.ShouldBe(user.Id);
            retained.VocabularyId.ShouldBeNull();
            retained.Word.ShouldBe(card.Word);
            retained.Meaning.ShouldBe(card.Meaning);
            retained.ContextSentence.ShouldBe(card.ContextSentence);
            retained.Paraphrase.ShouldBe(card.Paraphrase);
            var schedule = await db.ReviewItems.SingleAsync();
            schedule.Id.ShouldBe(review.Id);
            schedule.DueDate.ShouldBe(review.DueDate);
            schedule.LeitnerBox.ShouldBe(review.LeitnerBox);
            schedule.StreakCorrect.ShouldBe(review.StreakCorrect);
            (await db.ReviewEvents.SingleAsync()).Id.ShouldBe(completion.Id);
            (await db.ReviewEvents.SingleAsync()).ItemType.ShouldBe(ReviewItemType.Vocab);
            db.Model.FindEntityType(typeof(VocabularyWord))!.FindProperty("UserId").ShouldBeNull();
            var word = VocabularyWord.Create("Admin expression", "Equivalent", "Shared context", now);
            db.VocabularyWords.Add(word);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            (await db.VocabularyWords.SingleAsync()).Id.ShouldBe(word.Id);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE {database} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
