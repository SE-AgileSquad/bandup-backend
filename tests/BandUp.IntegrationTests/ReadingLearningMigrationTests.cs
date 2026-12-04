using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NpgsqlTypes;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ReadingLearningMigrationTests(BandUpTestEnvironment environment)
{
    private const string CommonParentHead = "20261203080934_AddStudyActivityTracking";
    private const string PreserveMeaning = "20261203111215_PreserveMeaningBeforeVocabularyDeduplication";
    private const string ReviewHistory = "20261203111216_AddVocabularyReviewHistory";
    private const string DetachHistory = "20261204100000_DetachDeletedReviewHistory";
    private const string LessonPractice = "20261204093736_AddTrainerLessonPractice";
    private static readonly string[] ReadingMigrations =
    [
        "20261204075717_AddReadingMistakeRetries",
        "20261204081944_AddParaphraseExerciseMetadata",
        "20261204085301_AddParaphraseTrainerSessions",
        "20261204092034_AddVocabularyCardMeaning",
        LessonPractice,
    ];
    private static readonly string[] DevelopmentMigrations =
    [
        "20261127105201_AddPassageAndWritingDurationMinutes",
        "20261127131837_AddContentPhotos",
        "20261127165133_AddLessonPhoto",
        ReviewHistory,
    ];

    [Fact]
    public async Task Reading_Learning_Upgrades_Preserve_Existing_Data_And_Constraints()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string[] upgrades = [PreserveMeaning, ReviewHistory, .. ReadingMigrations[..^1]];

        string database = $"bandup_reading_upgrade_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(environment.MigratedConnectionString))
        {
            await admin.OpenAsync(ct);
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync(ct);
        }

        string connectionString = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString)
        {
            Database = database,
        }.ConnectionString;
        await using var context = BandUpTestEnvironment.CreateContext(connectionString);
        await context.Database.MigrateAsync(CommonParentHead, ct);
        string[] applied = [.. await context.Database.GetAppliedMigrationsAsync(ct)];
        Assert.Equal(CommonParentHead, applied[^1]);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var seed = new NpgsqlCommand(SeedHistoricalRows, connection);
        await seed.ExecuteNonQueryAsync(ct);
        string before = await ReadLegacyRowsAsync(connection, ct);

        foreach (string upgrade in upgrades)
        {
            await context.Database.MigrateAsync(upgrade, ct);
            applied = [.. applied, upgrade];
            Assert.Equal(applied, (await context.Database.GetAppliedMigrationsAsync(ct)).ToArray());
        }

        Assert.Equal(before, await ReadLegacyRowsAsync(connection, ct));
        await using var legacyCard = new NpgsqlCommand(
            "SELECT meaning IS NULL FROM vocabulary.vocab_cards WHERE id = '00000000-0000-0000-0000-000000000008'",
            connection);
        Assert.True(Assert.IsType<bool>(await legacyCard.ExecuteScalarAsync(ct)));
        await using var legacyPair = new NpgsqlCommand(
            """
            SELECT status = 'Approved'
                AND ROW(distractor_one, distractor_two, exercise_explanation, lesson_id,
                        trainer_approved_at, trainer_approved_by, trainer_withdrawn_at, trainer_withdrawn_by)
                    IS NULL
            FROM vocabulary.paraphrase_pairs
            """, connection);
        Assert.True(Assert.IsType<bool>(await legacyPair.ExecuteScalarAsync(ct)));

        await using var seedTrainer = new NpgsqlCommand(SeedHistoricalTrainerRows, connection);
        await seedTrainer.ExecuteNonQueryAsync(ct);
        string trainerBefore = await ReadTrainerRowsAsync(connection, ct);
        await context.Database.MigrateAsync(LessonPractice, ct);
        applied = [.. applied, LessonPractice];
        Assert.Equal(applied, (await context.Database.GetAppliedMigrationsAsync(ct)).ToArray());
        Assert.Equal(trainerBefore, await ReadTrainerRowsAsync(connection, ct));
        await using var legacySessions = new NpgsqlCommand(
            "SELECT count(*) FROM vocabulary.paraphrase_trainer_sessions WHERE lesson_id IS NULL", connection);
        Assert.Equal(3L, Assert.IsType<long>(await legacySessions.ExecuteScalarAsync(ct)));

        await AssertUpgradeSchemaAsync(connection, ct);
        await AssertLessonPracticeConstraintsAsync(connection, ct);
        await AssertDuplicateReviewRejectedAsync(connection, "Vocab", "ix_review_items_user_id_vocab_card_id", ct);
        await AssertDuplicateReviewRejectedAsync(connection, "Paraphrase", "ix_review_items_user_id_paraphrase_pair_id", ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Both_Parent_Schemas_Upgrade_With_Their_Existing_Data(bool readingParent)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string database = $"bandup_parent_upgrade_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(environment.MigratedConnectionString);
        await admin.OpenAsync(ct);
        await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync(ct);
        try
        {
            string connectionString = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString)
            {
                Database = database,
            }.ConnectionString;
            await using var context = BandUpTestEnvironment.CreateContext(connectionString);
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(ct);
            string[] migrations = [.. context.Database.GetMigrations()];
            int commonHeadIndex = Array.IndexOf(migrations, CommonParentHead);
            Assert.True(commonHeadIndex >= 0);
            string[] commonMigrations = [.. migrations[..(commonHeadIndex + 1)].Except(DevelopmentMigrations, StringComparer.Ordinal)];
            string[] parentMigrations = [.. commonMigrations, .. (readingParent ? ReadingMigrations : DevelopmentMigrations)];
            string[] missing = [.. (readingParent ? DevelopmentMigrations : ReadingMigrations), PreserveMeaning, DetachHistory];
            IMigrator migrator = context.GetService<IMigrator>();
            // Replay the common ancestor first. Development merged the older media and duration IDs later.
            foreach (string migration in parentMigrations)
            {
                int index = Array.IndexOf(migrations, migration);
                // Use the previous ID in the merged list to generate only this migration and its history entry.
                await ExecuteAsync(migrator.GenerateScript(index == 0 ? "0" : migrations[index - 1], migration));
            }

            // The first connection bootstrapped the shared Npgsql type cache on the empty database.
            // Initial created citext through raw SQL, so refresh the catalog before EF opens its connection.
            await connection.ReloadTypesAsync(ct);
            Assert.Equal(parentMigrations.Order(StringComparer.Ordinal),
                await context.Database.GetAppliedMigrationsAsync(ct));
            Assert.Equal(migrations.Where(migration => missing.Contains(migration, StringComparer.Ordinal)),
                await context.Database.GetPendingMigrationsAsync(ct));
            await AssertWordTypeAsync(readingParent ? "text" : "citext");

            await ExecuteAsync(SeedHistoricalRows);
            await ExecuteAsync(SeedWritingPrompt);
            string? trainerBefore = null;
            if (readingParent)
            {
                await ExecuteAsync(SeedHistoricalTrainerRows);
                await ExecuteAsync("""
                    INSERT INTO vocabulary.vocab_cards (id, user_id, word, context_sentence, created_at, meaning)
                    SELECT gen_random_uuid(), user_id, ' NEST ', context_sentence, created_at + interval '1 day',
                           'A bird shelter'
                    FROM vocabulary.vocab_cards;

                    INSERT INTO exams.mistake_retries
                        (id, attempt_id, question_id, selected_answer, is_correct, retried_at, idempotency_key)
                    VALUES (gen_random_uuid(), '00000000-0000-0000-0000-00000000000c',
                            '00000000-0000-0000-0000-000000000003', 'True', true, '2026-11-08T10:01:00Z', 'kept-retry');

                    UPDATE vocabulary.paraphrase_trainer_sessions
                    SET mode = 'LessonPractice', lesson_id = '00000000-0000-0000-0000-00000000000b'
                    WHERE mode = 'GeneralPractice';
                    """);
                trainerBefore = await ReadTrainerRowsAsync(connection, ct);
            }
            else
            {
                await ExecuteAsync("""
                    INSERT INTO learning.lessons (id, title, body, question_type, sort_order, status)
                    VALUES ('00000000-0000-0000-0000-00000000000b', 'Practice lesson', 'Compare meanings.',
                            'TrueFalseNotGiven', 1, 'Published');

                    INSERT INTO media.images (id, storage_key, format, content_type, size_bytes, uploaded_by, created_at)
                    VALUES ('00000000-0000-0000-0000-00000000000d', 'upgrade-image', 'png', 'image/png', 100,
                            '00000000-0000-0000-0000-000000000001', '2026-11-08T10:00:00Z');
                    UPDATE content.passages SET duration_minutes = 27, photo_id = '00000000-0000-0000-0000-00000000000d';
                    UPDATE writing.writing_prompts SET duration_minutes = 53, photo_id = '00000000-0000-0000-0000-00000000000d';
                    UPDATE learning.lessons SET photo_id = '00000000-0000-0000-0000-00000000000d';
                    UPDATE vocabulary.vocab_cards SET paraphrase = 'Bird shelter';

                    INSERT INTO vocabulary.review_events
                        (id, user_id, review_item_id, is_correct, reviewed_at_utc, time_zone_id,
                         idempotency_key, leitner_box, due_date, streak_correct)
                    SELECT '00000000-0000-0000-0000-00000000000e', user_id, id, true, last_reviewed_at, 'UTC',
                           'kept-key', leitner_box, due_date, streak_correct
                    FROM vocabulary.review_items WHERE item_type = 'Vocab';
                    """);
            }

            await context.Database.MigrateAsync(ct);
            Assert.Empty(await context.Database.GetPendingMigrationsAsync(ct));
            Assert.Equal(migrations, (await context.Database.GetAppliedMigrationsAsync(ct)).ToArray());
            Assert.False(context.Database.HasPendingModelChanges());
            await AssertWordTypeAsync("citext");

            var card = await context.VocabCards.SingleAsync(ct);
            Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000008"), card.Id);
            Assert.Equal("nest", card.Word);
            var schedule = await context.ReviewItems.SingleAsync(item => item.VocabCardId == card.Id, ct);
            Assert.Equal(Guid.Parse("00000000-0000-0000-0000-000000000009"), schedule.Id);
            Assert.Equal(3, schedule.LeitnerBox);
            Assert.Equal(new DateOnly(2026, 11, 12), schedule.DueDate);
            var passage = await context.Passages.SingleAsync(ct);
            var writing = await context.WritingPrompts.SingleAsync(ct);
            var lesson = await context.Lessons.SingleAsync(ct);
            Assert.Equal("Compare meanings.", lesson.Body);
            Assert.Equal("Birds build nests in spring.", passage.Body);
            if (readingParent)
            {
                Assert.Equal("A bird shelter", card.Meaning);
                Assert.Equal(trainerBefore, await ReadTrainerRowsAsync(connection, ct));
                Assert.Equal(lesson.Id, (await context.ParaphraseTrainerSessions.SingleAsync(row => row.LessonId != null, ct)).LessonId);
                Assert.Equal("kept-retry", (await context.MistakeRetries.SingleAsync(ct)).IdempotencyKey);
                Assert.False(await context.ReviewEvents.AnyAsync(ct));
                Assert.Equal(20, passage.DurationMinutes);
                Assert.Equal(40, writing.DurationMinutes);
                Assert.Null(passage.PhotoId);
                Assert.Null(writing.PhotoId);
                Assert.Null(lesson.PhotoId);
            }
            else
            {
                Assert.Null(card.Meaning);
                Assert.Equal("Bird shelter", card.Paraphrase);
                var completion = await context.ReviewEvents.SingleAsync(ct);
                Assert.Equal(Guid.Parse("00000000-0000-0000-0000-00000000000e"), completion.Id);
                Assert.Equal(schedule.Id, completion.ReviewItemId);
                Assert.Equal(schedule.Id, completion.ActiveReviewItemId);
                Assert.Equal(schedule.DueDate, completion.DueDate);
                Assert.Equal("kept-key", completion.IdempotencyKey);
                var image = await context.MediaImages.SingleAsync(ct);
                Assert.Equal("upgrade-image", image.StorageKey);
                Assert.Equal(image.Id, passage.PhotoId);
                Assert.Equal(image.Id, writing.PhotoId);
                Assert.Equal(image.Id, lesson.PhotoId);
                Assert.Equal(27, passage.DurationMinutes);
                Assert.Equal(53, writing.DurationMinutes);
                Assert.False(await context.ParaphraseTrainerSessions.AnyAsync(ct));
                Assert.False(await context.MistakeRetries.AnyAsync(ct));
            }

            async Task ExecuteAsync(string sql)
            {
                await using var command = new NpgsqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync(ct);
            }

            async Task AssertWordTypeAsync(string expected)
            {
                await using var command = new NpgsqlCommand("SELECT word FROM vocabulary.vocab_cards LIMIT 0", connection);
                await using var reader = await command.ExecuteReaderAsync(ct);
                Assert.Equal(expected, reader.GetPostgresType(0).Name);
            }
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE {database} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private const string SeedWritingPrompt =
        """
        INSERT INTO writing.writing_prompts
            (id, title, task_text, essay_type, min_words, max_words, status, created_by, created_at, updated_at)
        VALUES (gen_random_uuid(), 'Upgrade writing', 'Write an essay.', 'Opinion', 100, 350, 'Draft',
                '00000000-0000-0000-0000-000000000001', '2026-11-08T10:00:00Z', '2026-11-08T10:00:00Z');
        """;

    private static async Task<string> ReadTrainerRowsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT jsonb_build_object(
                'sessions', (SELECT jsonb_agg(to_jsonb(s) - 'lesson_id' ORDER BY s.id)
                    FROM vocabulary.paraphrase_trainer_sessions s),
                'exercises', (SELECT jsonb_agg(to_jsonb(e) ORDER BY e.id)
                    FROM vocabulary.paraphrase_trainer_exercises e),
                'reviews', (SELECT jsonb_agg(to_jsonb(r) ORDER BY r.id) FROM vocabulary.review_items r)
            )::text
            """, connection);
        return Assert.IsType<string>(await command.ExecuteScalarAsync(ct));
    }

    private static async Task AssertLessonPracticeConstraintsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        Guid lesson = Guid.Parse("00000000-0000-0000-0000-00000000000b");
        Guid attempt = Guid.Parse("00000000-0000-0000-0000-000000000005");
        await RejectAsync("LessonPractice", null, null, PostgresErrorCodes.CheckViolation, "ck_trainer_sessions_lesson");
        await RejectAsync("GeneralPractice", lesson, null, PostgresErrorCodes.CheckViolation, "ck_trainer_sessions_lesson");
        await RejectAsync("LessonPractice", lesson, attempt, PostgresErrorCodes.CheckViolation, "ck_trainer_sessions_attempt");
        await RejectAsync("Unknown", null, null, PostgresErrorCodes.CheckViolation, "paraphrase_trainer_sessions_mode_check");
        await RejectAsync("LessonPractice", Guid.NewGuid(), null, PostgresErrorCodes.ForeignKeyViolation,
            "fk_paraphrase_trainer_sessions_lessons_lesson_id");
        Assert.Equal(1, await InsertAsync("LessonPractice", lesson, null));
        await using var deleteLesson = new NpgsqlCommand("DELETE FROM learning.lessons WHERE id = @lesson", connection);
        deleteLesson.Parameters.AddWithValue("lesson", lesson);
        var restricted = await Assert.ThrowsAsync<PostgresException>(() => deleteLesson.ExecuteNonQueryAsync(ct));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, restricted.SqlState);
        Assert.Equal("fk_paraphrase_trainer_sessions_lessons_lesson_id", restricted.ConstraintName);

        async Task RejectAsync(string mode, Guid? lessonId, Guid? attemptId, string code, string constraint)
        {
            var failure = await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(mode, lessonId, attemptId));
            Assert.Equal(code, failure.SqlState);
            Assert.Equal(constraint, failure.ConstraintName);
        }

        async Task<int> InsertAsync(string mode, Guid? lessonId, Guid? attemptId)
        {
            await using var command = new NpgsqlCommand(
                """
                INSERT INTO vocabulary.paraphrase_trainer_sessions
                    (id, user_id, mode, lesson_id, attempt_id, time_zone, created_at, expires_at)
                VALUES (gen_random_uuid(), '00000000-0000-0000-0000-000000000001', @mode, @lesson, @attempt,
                        'UTC', '2026-11-09T10:00:00Z', '2026-11-09T10:15:00Z')
                """, connection);
            command.Parameters.AddWithValue("mode", mode);
            command.Parameters.AddWithValue("lesson", NpgsqlDbType.Uuid, (object?)lessonId ?? DBNull.Value);
            command.Parameters.AddWithValue("attempt", NpgsqlDbType.Uuid, (object?)attemptId ?? DBNull.Value);
            return await command.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<string> ReadLegacyRowsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT jsonb_build_object(
                'users', (SELECT jsonb_agg(to_jsonb(u) ORDER BY u.id) FROM identity.users u),
                'passage', (SELECT to_jsonb(p) FROM content.passages p),
                'question', (SELECT to_jsonb(q) FROM content.questions q),
                'key', (SELECT to_jsonb(k) FROM content.answer_keys k),
                'attempt', (SELECT to_jsonb(a) FROM exams.attempts a),
                'answer', (SELECT to_jsonb(a) FROM exams.attempt_answers a),
                'pair', (SELECT to_jsonb(p) - ARRAY[
                    'distractor_one', 'distractor_two', 'exercise_explanation', 'lesson_id',
                    'trainer_approved_at', 'trainer_approved_by', 'trainer_withdrawn_at', 'trainer_withdrawn_by'
                ] FROM vocabulary.paraphrase_pairs p),
                'card', (SELECT to_jsonb(c) - ARRAY['meaning', 'paraphrase'] FROM vocabulary.vocab_cards c),
                'reviews', (SELECT jsonb_agg(to_jsonb(r) ORDER BY r.id) FROM vocabulary.review_items r)
            )::text
            """, connection);
        return Assert.IsType<string>(await command.ExecuteScalarAsync(ct));
    }

    private static async Task AssertUpgradeSchemaAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            WITH targets AS (
                SELECT unnest(ARRAY['exams.mistake_retries'::regclass,
                    'vocabulary.paraphrase_pairs'::regclass,
                    'vocabulary.paraphrase_trainer_sessions'::regclass,
                    'vocabulary.paraphrase_trainer_exercises'::regclass]) AS id
            )
            SELECT con.contype::text || ':' || con.conname::text
            FROM pg_constraint con JOIN targets ON con.conrelid = targets.id
            WHERE con.convalidated
            UNION ALL
            SELECT CASE WHEN NOT idx.indisunique THEN 'i:' WHEN idx.indpred IS NULL THEN 'u:' ELSE 'partial:' END
                || index_class.relname::text
            FROM pg_index idx JOIN targets ON idx.indrelid = targets.id
            JOIN pg_class index_class ON index_class.oid = idx.indexrelid
            WHERE idx.indisvalid
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        HashSet<string> actual = new(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct))
        {
            actual.Add(reader.GetString(0));
        }

        string[] expected =
        [
            "p:pk_mistake_retries",
            "f:fk_mistake_retries_attempts_attempt_id",
            "f:fk_mistake_retries_questions_question_id",
            "i:ix_mistake_retries_occurrence_latest",
            "i:ix_mistake_retries_question_id",
            "u:ux_mistake_retries_occurrence_key",
            "c:ck_paraphrase_pairs_exercise_fields",
            "c:ck_paraphrase_pairs_trainer_approval",
            "c:ck_paraphrase_pairs_trainer_withdrawal",
            "f:fk_paraphrase_pairs_lessons_lesson_id",
            "f:fk_paraphrase_pairs_users_trainer_approved_by",
            "f:fk_paraphrase_pairs_users_trainer_withdrawn_by",
            "i:ix_paraphrase_pairs_lesson_id",
            "i:ix_paraphrase_pairs_trainer_approved_by",
            "i:ix_paraphrase_pairs_trainer_withdrawn_by",
            "p:pk_paraphrase_trainer_sessions",
            "c:ck_trainer_sessions_attempt",
            "c:ck_trainer_sessions_lesson",
            "c:ck_trainer_sessions_expiry",
            "c:paraphrase_trainer_sessions_mode_check",
            "f:fk_paraphrase_trainer_sessions_attempts_attempt_id",
            "f:fk_paraphrase_trainer_sessions_lessons_lesson_id",
            "f:fk_paraphrase_trainer_sessions_users_user_id",
            "i:ix_paraphrase_trainer_sessions_attempt_id",
            "i:ix_paraphrase_trainer_sessions_lesson_id",
            "i:ix_paraphrase_trainer_sessions_user_id",
            "p:pk_paraphrase_trainer_exercises",
            "c:ck_trainer_exercises_answer",
            "c:ck_trainer_exercises_opportunity",
            "c:ck_trainer_exercises_options",
            "c:ck_trainer_exercises_position",
            "c:ck_trainer_exercises_schedule",
            "f:fk_paraphrase_trainer_exercises_paraphrase_pairs_paraphrase_pa~",
            "f:fk_paraphrase_trainer_exercises_paraphrase_trainer_sessions_se~",
            "i:ix_paraphrase_trainer_exercises_paraphrase_pair_id",
            "partial:ix_paraphrase_trainer_exercises_session_id_idempotency_key",
            "u:ix_paraphrase_trainer_exercises_session_id_paraphrase_pair_id",
            "u:ix_paraphrase_trainer_exercises_session_id_position",
        ];
        Assert.Empty(expected.Except(actual, StringComparer.Ordinal));
    }

    private static async Task AssertDuplicateReviewRejectedAsync(
        NpgsqlConnection connection, string itemType, string expectedIndex, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO vocabulary.review_items
                (id, user_id, item_type, vocab_card_id, paraphrase_pair_id, due_date, leitner_box, streak_correct)
            SELECT gen_random_uuid(), user_id, item_type, vocab_card_id, paraphrase_pair_id,
                   due_date, leitner_box, streak_correct
            FROM vocabulary.review_items
            WHERE item_type = @itemType
            """, connection);
        command.Parameters.AddWithValue("itemType", itemType);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, exception.SqlState);
        Assert.Equal(expectedIndex, exception.ConstraintName);
    }

    // Seed Trainer rows after its original tables exist and before the lesson column is added.
    private const string SeedHistoricalTrainerRows =
        """
        INSERT INTO learning.lessons (id, title, body, question_type, sort_order, status)
        VALUES ('00000000-0000-0000-0000-00000000000b', 'Practice lesson', 'Compare meanings.',
                'TrueFalseNotGiven', 1, 'Published');

        INSERT INTO learning.lesson_examples (id, lesson_id, evidence_sentence, paraphrase, sort_order)
        VALUES (gen_random_uuid(), '00000000-0000-0000-0000-00000000000b',
                'Birds build nests in spring.', 'Birds make nests in spring.', 1);

        INSERT INTO exams.attempts
            (id, user_id, passage_id, status, started_at, expires_at, submitted_at, raw_score, total_questions, approx_band)
        VALUES ('00000000-0000-0000-0000-00000000000c', '00000000-0000-0000-0000-000000000001',
                '00000000-0000-0000-0000-000000000002', 'Submitted', '2026-11-07T10:00:00Z',
                '2026-11-07T10:20:00Z', '2026-11-07T10:05:00Z', 0, 1, 0.0);

        INSERT INTO exams.attempt_answers (id, attempt_id, question_id, selected_answer, is_correct)
        VALUES (gen_random_uuid(), '00000000-0000-0000-0000-00000000000c',
                '00000000-0000-0000-0000-000000000003', 'False', false);

        INSERT INTO vocabulary.paraphrase_pairs
            (id, question_id, created_by, source_sentence, equivalent_sentence, status,
             distractor_one, distractor_two, exercise_explanation, trainer_approved_at, trainer_approved_by)
        SELECT gen_random_uuid(),
               CASE WHEN linked THEN '00000000-0000-0000-0000-000000000003'::uuid END,
               '00000000-0000-0000-0000-000000000001', source, 'Birds make nests in spring.', 'Approved',
               'Birds avoid nests.', 'Birds build nests in winter.', 'Only the equivalent preserves the season.',
               '2026-11-02T10:00:00Z', '00000000-0000-0000-0000-000000000001'
        FROM (VALUES (true, 'Reading trainer fixture'), (false, 'General trainer fixture')) AS fixture(linked, source);

        INSERT INTO vocabulary.paraphrase_trainer_sessions
            (id, user_id, attempt_id, mode, time_zone, created_at, expires_at)
        SELECT gen_random_uuid(), '00000000-0000-0000-0000-000000000001',
               CASE WHEN mode = 'ReadingMistakes' THEN '00000000-0000-0000-0000-00000000000c'::uuid END,
               mode, 'UTC', started, started + interval '15 minutes'
        FROM (VALUES ('GeneralPractice', '2026-11-06T10:00:00Z'::timestamptz),
                     ('ReadingMistakes', '2026-11-08T10:00:00Z'::timestamptz),
                     ('DueReviews', '2026-11-08T11:00:00Z'::timestamptz)) AS fixture(mode, started);

        INSERT INTO vocabulary.paraphrase_trainer_exercises
            (id, session_id, paraphrase_pair_id, position, correct_option_id, first_distractor_id, second_distractor_id,
             initial_review, expected_due_date, selected_option_id, idempotency_key, answered_at,
             next_due_date, leitner_box_after, streak_correct_after)
        SELECT gen_random_uuid(), s.id, p.id, 1, options.correct, options.wrong, gen_random_uuid(),
               s.mode <> 'DueReviews', CASE WHEN s.mode = 'DueReviews' THEN DATE '2026-11-08' END,
               CASE WHEN s.mode = 'ReadingMistakes' THEN options.wrong ELSE options.correct END,
               'fixture-answer', s.created_at + interval '1 minute',
               CASE s.mode WHEN 'DueReviews' THEN DATE '2026-11-12' WHEN 'GeneralPractice' THEN DATE '2026-11-08'
                   ELSE DATE '2026-11-09' END,
               CASE s.mode WHEN 'DueReviews' THEN 3 WHEN 'GeneralPractice' THEN 2 ELSE 1 END,
               CASE s.mode WHEN 'DueReviews' THEN 2 WHEN 'GeneralPractice' THEN 1 ELSE 0 END
        FROM vocabulary.paraphrase_trainer_sessions s
        JOIN vocabulary.paraphrase_pairs p ON p.source_sentence =
            CASE WHEN s.mode = 'ReadingMistakes' THEN 'Reading trainer fixture' ELSE 'General trainer fixture' END
        CROSS JOIN LATERAL (
            SELECT gen_random_uuid() AS correct, gen_random_uuid() AS wrong WHERE s.id IS NOT NULL
        ) options;

        INSERT INTO vocabulary.review_items
            (id, user_id, item_type, paraphrase_pair_id, due_date, leitner_box, streak_correct, last_reviewed_at)
        SELECT gen_random_uuid(), s.user_id, 'Paraphrase', e.paraphrase_pair_id, e.next_due_date,
               e.leitner_box_after, e.streak_correct_after, e.answered_at
        FROM vocabulary.paraphrase_trainer_exercises e
        JOIN vocabulary.paraphrase_trainer_sessions s ON s.id = e.session_id
        WHERE s.mode IN ('ReadingMistakes', 'DueReviews');
        """;

    // Seed against the historical schema, before the current EF model can be used.
    private const string SeedHistoricalRows =
        """
        INSERT INTO identity.users (id, email, display_name, password_hash, created_at, email_verified_at)
        VALUES ('00000000-0000-0000-0000-000000000001', 'upgrade-learner@example.test', 'Upgrade Learner',
                'test-only', '2026-11-01T10:00:00Z', '2026-11-01T10:00:00Z');

        INSERT INTO content.passages (id, title, body, source_note, usage_basis, created_by, status, version, published_at)
        VALUES ('00000000-0000-0000-0000-000000000002', 'Birds', 'Birds build nests in spring.', 'Test fixture',
                'Written in-house.', '00000000-0000-0000-0000-000000000001', 'Published', 1, '2026-11-01T10:00:00Z');

        INSERT INTO content.questions (id, passage_id, type, status, prompt, sort_order, evidence_sentence, explanation)
        VALUES ('00000000-0000-0000-0000-000000000003', '00000000-0000-0000-0000-000000000002',
                'TrueFalseNotGiven', 'Published', 'Birds build nests in spring.', 1,
                'Birds build nests in spring.', 'The passage states this directly.');

        INSERT INTO content.answer_keys (id, question_id, correct_answer, accepted_variants, verified_at, verified_by)
        VALUES ('00000000-0000-0000-0000-000000000004', '00000000-0000-0000-0000-000000000003',
                'True', ARRAY[]::text[], '2026-11-01T10:00:00Z', '00000000-0000-0000-0000-000000000001');

        INSERT INTO exams.attempts
            (id, user_id, passage_id, status, started_at, expires_at, submitted_at, raw_score, total_questions, approx_band)
        VALUES ('00000000-0000-0000-0000-000000000005', '00000000-0000-0000-0000-000000000001',
                '00000000-0000-0000-0000-000000000002', 'Submitted', '2026-11-02T10:00:00Z',
                '2026-11-02T11:00:00Z', '2026-11-02T10:05:00Z', 1, 1, 9.0);

        INSERT INTO exams.attempt_answers (id, attempt_id, question_id, selected_answer, is_correct)
        VALUES ('00000000-0000-0000-0000-000000000006', '00000000-0000-0000-0000-000000000005',
                '00000000-0000-0000-0000-000000000003', 'True', true);

        INSERT INTO vocabulary.paraphrase_pairs (id, created_by, question_id, source_sentence, equivalent_sentence, status)
        VALUES ('00000000-0000-0000-0000-000000000007', '00000000-0000-0000-0000-000000000001',
                '00000000-0000-0000-0000-000000000003', 'Birds build nests in spring.',
                'Birds make their nests in springtime.', 'Approved');

        INSERT INTO vocabulary.vocab_cards (id, user_id, source_question_id, word, context_sentence, created_at)
        VALUES ('00000000-0000-0000-0000-000000000008', '00000000-0000-0000-0000-000000000001',
                '00000000-0000-0000-0000-000000000003', 'nest', 'Birds build nests in spring.', '2026-11-02T10:06:00Z');

        INSERT INTO vocabulary.review_items
            (id, user_id, item_type, vocab_card_id, paraphrase_pair_id, due_date, leitner_box, streak_correct, last_reviewed_at)
        VALUES ('00000000-0000-0000-0000-000000000009', '00000000-0000-0000-0000-000000000001',
                'Vocab', '00000000-0000-0000-0000-000000000008', NULL, '2026-11-12', 3, 2, '2026-11-08T10:00:00Z'),
               ('00000000-0000-0000-0000-00000000000a', '00000000-0000-0000-0000-000000000001',
                'Paraphrase', NULL, '00000000-0000-0000-0000-000000000007', '2026-11-10', 2, 1, '2026-11-08T10:00:00Z');
        """;
}
