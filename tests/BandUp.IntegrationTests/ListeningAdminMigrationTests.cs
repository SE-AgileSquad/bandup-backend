using BandUp.Domain.Identity;
using BandUp.Domain.Listening;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Shouldly;
namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ListeningAdminMigrationTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Legacy_Fixture_Attempts_Are_Preserved_And_References_Can_Be_Added_After_Importing_Their_Exact_Content()
    {
        var connection = await environment.CreateIsolatedMigratedDatabaseAsync(TestContext.Current.CancellationToken);
        var fixture = new ListeningFixture(); var recording = fixture.Recording; Guid attemptId; Guid userId;
        string[] pendingMigrations;
        await using (var db = BandUpTestEnvironment.CreateContext(connection))
        {
            var migrations = db.Database.GetMigrations().ToArray();
            int index = Array.FindIndex(migrations, m => m.EndsWith("_AddListeningContentReferences", StringComparison.Ordinal));
            index.ShouldBeGreaterThan(0);
            pendingMigrations = migrations[index..];
            await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            var user = User.Create($"migration-{Guid.NewGuid():N}@example.test", "Existing learner", "hash", DateTimeOffset.UtcNow); userId = user.Id;
            var attempt = ListeningAttempt.Prepare(user.Id, recording.RecordingId, recording.RecordingVersionId, recording.Title, recording.Part, recording.Audio.AudioAssetId, recording.Audio.DurationMs, DateTimeOffset.UtcNow);
            attemptId = attempt.Id; db.Users.Add(user); db.ListeningAttempts.Add(attempt); await db.SaveChangesAsync();
            var failure = await Should.ThrowAsync<PostgresException>(() => db.Database.MigrateAsync());
            failure.MessageText.ShouldContain("No attempt data has been deleted");
        }
        await using (var verify = BandUpTestEnvironment.CreateContext(connection))
        {
            (await verify.ListeningAttempts.SingleAsync()).Id.ShouldBe(attemptId);
            (await verify.Database.GetPendingMigrationsAsync()).ShouldBe(pendingMigrations);
        }
        await fixture.SeedAsync(connection, userId);
        await using var completed = BandUpTestEnvironment.CreateContext(connection);
        await completed.Database.MigrateAsync();
        (await completed.ListeningAttempts.SingleAsync()).Id.ShouldBe(attemptId);
        completed.Database.HasPendingModelChanges().ShouldBeFalse();
        (await completed.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
    }
}
