using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ReadingLearningMigrationTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task Reading_Learning_Upgrades_Preserve_Existing_Data_And_Constraints()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string baseline = "20261203080934_AddStudyActivityTracking";
        string[] upgrades =
        [
            "20261204075717_AddReadingMistakeRetries",
            "20261204081944_AddParaphraseExerciseMetadata",
            "20261204085301_AddParaphraseTrainerSessions",
            "20261204092034_AddVocabularyCardMeaning",
        ];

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
        await context.Database.MigrateAsync(baseline, ct);
        string[] applied = [.. await context.Database.GetAppliedMigrationsAsync(ct)];
        Assert.Equal(baseline, applied[^1]);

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

        await AssertUpgradeSchemaAsync(connection, ct);
        await AssertDuplicateReviewRejectedAsync(connection, "Vocab", "ix_review_items_user_id_vocab_card_id", ct);
        await AssertDuplicateReviewRejectedAsync(connection, "Paraphrase", "ix_review_items_user_id_paraphrase_pair_id", ct);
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
                'card', (SELECT to_jsonb(c) - 'meaning' FROM vocabulary.vocab_cards c),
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
            "c:ck_trainer_sessions_expiry",
            "c:paraphrase_trainer_sessions_mode_check",
            "f:fk_paraphrase_trainer_sessions_attempts_attempt_id",
            "f:fk_paraphrase_trainer_sessions_users_user_id",
            "i:ix_paraphrase_trainer_sessions_attempt_id",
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
