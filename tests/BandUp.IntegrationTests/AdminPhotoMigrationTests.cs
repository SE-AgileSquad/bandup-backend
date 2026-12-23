using BandUp.Domain.Media;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class AdminPhotoMigrationTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Current_Development_Database_Can_Apply_Older_Photo_And_Duration_Migrations_Without_Losing_Content()
    {
        string database = $"photo_merge_upgrade_{Guid.NewGuid():N}";
        await using NpgsqlConnection admin = new(environment.MigratedConnectionString);
        await admin.OpenAsync();
        await using (NpgsqlCommand create = new($"CREATE DATABASE {database}", admin))
        {
            await create.ExecuteNonQueryAsync();
        }
        try
        {
            string connection = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString) { Database = database }.ConnectionString;
            await using BandUpDbContext db = BandUpTestEnvironment.CreateContext(connection);
            IMigrator migrator = db.GetService<IMigrator>();
            string[] all = db.Database.GetMigrations().ToArray();
            string[] branchMigrations = all.Where(IsPhotoBranchMigration).ToArray();
            branchMigrations.Length.ShouldBe(3);
            // The newer profile-photo migration depends on media.images from this branch.
            // It must remain pending as well when recreating the pre-photo database.
            string[] pendingMigrations = all.Where(name => IsPhotoBranchMigration(name)
                || name.EndsWith("_AddUserProfilePhoto", StringComparison.Ordinal)).ToArray();
            pendingMigrations.Length.ShouldBe(4);
            await db.Database.OpenConnectionAsync();
            // Recreate development without the photo migrations or their later dependent migration.
            // Each generated script contains only
            // one migration and its actual history entry; no migration is falsely marked applied.
            for (int index = 0; index < all.Length; index++)
            {
                if (pendingMigrations.Contains(all[index]))
                {
                    continue;
                }
                string script = migrator.GenerateScript(index == 0 ? "0" : all[index - 1], all[index]);
                // Generated SQL can contain JSON braces; execute it verbatim, without
                // ExecuteSqlRaw's composite-format placeholder processing.
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = script;
                await command.ExecuteNonQueryAsync();
            }
            (await db.Database.GetPendingMigrationsAsync()).ShouldBe(pendingMigrations);
            Guid userId = Guid.NewGuid(), passageId = Guid.NewGuid(), promptId = Guid.NewGuid(), lessonId = Guid.NewGuid();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO identity.users (id, email, display_name, password_hash, role, is_active, created_at)
                VALUES ({userId}, 'photo-upgrade@example.test', 'Admin', 'test-hash', 'Admin', true, {now});
                INSERT INTO content.passages (id, title, body, source_note, usage_basis, status, version, created_by)
                VALUES ({passageId}, 'Existing reading', 'Existing reading text', 'Team', 'Original', 'Draft', 1, {userId});
                INSERT INTO writing.writing_prompts
                    (id, title, task_text, essay_type, min_words, max_words, status, created_by, created_at, updated_at)
                VALUES ({promptId}, 'Existing writing', 'Existing writing text', 'Opinion', 100, 350, 'Draft', {userId}, {now}, {now});
                INSERT INTO learning.lessons (id, title, body, question_type, sort_order, status)
                VALUES ({lessonId}, 'Existing lesson', 'Existing lesson text', 'TrueFalseNotGiven', 1, 'Draft');
                """);
            await db.Database.MigrateAsync();
            var passage = await db.Passages.SingleAsync(item => item.Id == passageId);
            var prompt = await db.WritingPrompts.SingleAsync(item => item.Id == promptId);
            var lesson = await db.Lessons.SingleAsync(item => item.Id == lessonId);
            passage.Body.ShouldBe("Existing reading text");
            prompt.TaskText.ShouldBe("Existing writing text");
            lesson.Body.ShouldBe("Existing lesson text");
            passage.DurationMinutes.ShouldBe(20);
            prompt.DurationMinutes.ShouldBe(40);
            passage.PhotoId.ShouldBeNull();
            prompt.PhotoId.ShouldBeNull();
            lesson.PhotoId.ShouldBeNull();
            (await db.Users.Where(user => user.Id == userId).Select(user => user.PhotoId).SingleAsync()).ShouldBeNull();
            MediaImage image = MediaImage.Reserve("png", "image/png", 100, userId, now);
            db.MediaImages.Add(image);
            passage.SetPhoto(image.Id);
            prompt.SetPhoto(image.Id, now);
            lesson.SetPhoto(image.Id);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            (await db.Passages.SingleAsync(item => item.Id == passageId)).PhotoId.ShouldBe(image.Id);
            (await db.WritingPrompts.SingleAsync(item => item.Id == promptId)).PhotoId.ShouldBe(image.Id);
            (await db.Lessons.SingleAsync(item => item.Id == lessonId)).PhotoId.ShouldBe(image.Id);
            (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
        }
        finally
        {
            await using NpgsqlCommand drop = new($"DROP DATABASE {database} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static bool IsPhotoBranchMigration(string migration) =>
        migration.EndsWith("_AddPassageAndWritingDurationMinutes", StringComparison.Ordinal)
        || migration.EndsWith("_AddContentPhotos", StringComparison.Ordinal)
        || migration.EndsWith("_AddLessonPhoto", StringComparison.Ordinal);
}
