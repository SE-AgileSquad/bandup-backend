using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
namespace BandUp.IntegrationTests;
[Collection(BandUpCollection.Name)]
public sealed class QuestionLessonMigrationTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Existing_Questions_Remain_Unlinked_And_Legacy_Defaults_Are_Not_Backfilled()
    {
        string database = "question_lessons_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(environment.MigratedConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin))
        {
            await create.ExecuteNonQueryAsync();
        }
        try
        {
            string connection = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString) { Database = database }.ConnectionString;
            await using var db = BandUpTestEnvironment.CreateContext(connection);
            string[] migrations = db.Database.GetMigrations().ToArray();
            int index = Array.FindIndex(migrations, name => name.EndsWith("_AddQuestionLessonLink", StringComparison.Ordinal));
            index.ShouldBeGreaterThan(0);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            var now = DateTimeOffset.UtcNow;
            var author = User.Create($"{Guid.NewGuid():N}@example.test", "Author", "hash", now);
            var lesson = Lesson.CreateDraft("Legacy default", "Body", QuestionType.TrueFalseNotGiven, 0);
            lesson.AddExample("Evidence", "Equivalent", 1);
            lesson.Publish();
            var passage = Passage.CreateDraft("Existing passage", "Body", "Team", "Original", author.Id);
            // Insert historical columns only; the current User model includes later migrations.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO identity.users (id, email, display_name, password_hash, role, is_active, created_at)
                VALUES ({author.Id}, {author.Email}, {author.DisplayName}, {author.PasswordHash}, 'User', true, {author.CreatedAt})
                """);
            db.AddRange(lesson, LessonMap.Create(lesson));
            await db.SaveChangesAsync();
            Guid questionId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO content.passages (id, title, body, source_note, usage_basis, status, version, created_by)
                VALUES ({passage.Id}, {passage.Title}, {passage.Body}, {passage.SourceNote}, {passage.UsageBasis}, 'Draft', 1, {author.Id});
                INSERT INTO content.questions (id, passage_id, type, prompt, sort_order, status)
                VALUES ({questionId}, {passage.Id}, 'TrueFalseNotGiven', 'Existing question', 1, 'Draft')
                """);
            db.ChangeTracker.Clear();
            await db.Database.MigrateAsync();
            (await db.Questions.SingleAsync()).LessonId.ShouldBeNull();
            (await db.Questions.SingleAsync()).Id.ShouldBe(questionId);
            (await db.Lessons.SingleAsync()).Id.ShouldBe(lesson.Id);
            (await db.LessonMaps.SingleAsync()).LessonId.ShouldBe(lesson.Id);
            db.Database.HasPendingModelChanges().ShouldBeFalse();
            (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE {database} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
