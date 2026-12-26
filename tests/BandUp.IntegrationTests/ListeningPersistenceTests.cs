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
public sealed class ListeningPersistenceTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task LST_08_Database_Enforces_One_Open_Attempt_One_Answer_Per_Slot_And_Matching_Version()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fixture = new ListeningFixture();
        var recording = fixture.Recording;
        var now = DateTimeOffset.UtcNow;
        var user = User.Create($"listening-constraints-{Guid.NewGuid():N}@example.com", "Constraint test", "test-hash", now);
        var attempt = ListeningAttempt.Prepare(user.Id, recording.RecordingId, recording.RecordingVersionId,
            recording.Title, recording.Part, recording.Audio.AudioAssetId, recording.Audio.DurationMs, now);
        attempt.Start(now, 30);
        var question = recording.Questions[0];
        attempt.SaveAnswer(question.AnswerSlotId, question.CorrectOptionId, null, now);

        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
            await fixture.SeedAsync(environment.MigratedConnectionString, user.Id);
            db.ListeningAttempts.Add(attempt);
            await db.SaveChangesAsync(ct);
        }

        await using (var duplicateDb = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            duplicateDb.ListeningAttempts.Add(ListeningAttempt.Prepare(user.Id, recording.RecordingId, recording.RecordingVersionId,
                recording.Title, recording.Part, recording.Audio.AudioAssetId, recording.Audio.DurationMs, now));
            var duplicate = await Should.ThrowAsync<DbUpdateException>(() => duplicateDb.SaveChangesAsync(ct));
            var postgres = duplicate.InnerException.ShouldBeOfType<PostgresException>();
            postgres.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
            postgres.ConstraintName.ShouldBe("ux_listening_attempts_user_version_open");
        }

        await using var verification = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        var duplicateAnswer = await Should.ThrowAsync<PostgresException>(() => verification.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO listening.attempt_answers (id, attempt_id, recording_version_id, answer_slot_id, text)
            VALUES ({Guid.NewGuid()}, {attempt.Id}, {attempt.RecordingVersionId}, {question.AnswerSlotId}, '3')
            """, ct));
        duplicateAnswer.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        duplicateAnswer.ConstraintName.ShouldBe("ux_listening_attempt_answers_attempt_slot");

        var foreignVersion = await Should.ThrowAsync<PostgresException>(() => verification.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO listening.attempt_answers (id, attempt_id, recording_version_id, answer_slot_id, text)
            VALUES ({Guid.NewGuid()}, {attempt.Id}, {Guid.NewGuid()}, {Guid.NewGuid()}, '3')
            """, ct));
        foreignVersion.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        foreignVersion.ConstraintName.ShouldBeOneOf("fk_listening_attempt_answers_attempt_version", "fk_attempt_answers_questions_recording_version_id_answer_slot_~");

        var invalidShape = await Should.ThrowAsync<PostgresException>(() => verification.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO listening.attempt_answers (id, attempt_id, recording_version_id, answer_slot_id, selected_option_id, text)
            VALUES ({Guid.NewGuid()}, {attempt.Id}, {attempt.RecordingVersionId}, {Guid.NewGuid()}, {Guid.NewGuid()}, '3')
            """, ct));
        invalidShape.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        invalidShape.ConstraintName.ShouldBe("listening_attempt_answers_shape_check");

        (await verification.ListeningAttemptAnswers.CountAsync(answer => answer.AttemptId == attempt.Id, ct)).ShouldBe(1);
    }

    [Fact]
    public async Task LST_08_Migration_Rolls_Back_Only_Learner_Tables_And_Reapplies_With_A_Matching_Model()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string connectionString = await environment.CreateIsolatedMigratedDatabaseAsync(ct);
        await using var db = BandUpTestEnvironment.CreateContext(connectionString);
        db.Database.HasPendingModelChanges().ShouldBeFalse();
        (await db.Database.GetPendingMigrationsAsync(ct)).ShouldBeEmpty();

        string[] migrations = db.Database.GetMigrations().ToArray();
        int listeningIndex = Array.FindIndex(migrations, name => name.EndsWith("_AddListeningLearnerAttempts", StringComparison.Ordinal));
        listeningIndex.ShouldBeGreaterThan(0);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[listeningIndex - 1], ct);

        (await db.Database.SqlQueryRaw<bool>("SELECT to_regclass('listening.attempts') IS NULL AS \"Value\"").SingleAsync(ct)).ShouldBeTrue();
        (await db.Database.SqlQueryRaw<bool>("SELECT to_regclass('listening.attempt_answers') IS NULL AS \"Value\"").SingleAsync(ct)).ShouldBeTrue();
        (await db.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_constraint
            WHERE conname = 'fk_attempts_users_user_id' AND conrelid = 'exams.attempts'::regclass
            """).SingleAsync(ct)).ShouldBe(1);

        await migrator.MigrateAsync(cancellationToken: ct);
        (await db.ListeningAttempts.Take(1).ToListAsync(ct)).ShouldBeEmpty();
        (await db.ListeningAttemptAnswers.Take(1).ToListAsync(ct)).ShouldBeEmpty();
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }
}
