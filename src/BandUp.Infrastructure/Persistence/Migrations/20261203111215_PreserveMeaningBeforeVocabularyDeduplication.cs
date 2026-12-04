using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BandUp.Infrastructure.Persistence.Migrations;

[DbContext(typeof(BandUpDbContext))]
[Migration("20261203111215_PreserveMeaningBeforeVocabularyDeduplication")]
public sealed class PreserveMeaningBeforeVocabularyDeduplication : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $preserve$
            BEGIN
                -- Only the Reading parent already has meaning on the legacy text column.
                IF EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'vocabulary' AND table_name = 'vocab_cards' AND column_name = 'meaning'
                ) AND EXISTS (
                    SELECT 1 FROM information_schema.columns
                    WHERE table_schema = 'vocabulary' AND table_name = 'vocab_cards'
                        AND column_name = 'word' AND data_type = 'text'
                ) THEN
                    LOCK TABLE vocabulary.vocab_cards IN ACCESS EXCLUSIVE MODE;
                    WITH variants AS (
                        SELECT id, first_value(id) OVER canonical AS keep_id,
                            first_value(meaning) OVER (
                                PARTITION BY user_id, btrim(word)::citext
                                ORDER BY (meaning IS NULL), created_at, id
                            ) AS retained_meaning
                        FROM vocabulary.vocab_cards
                        WINDOW canonical AS (
                            PARTITION BY user_id, btrim(word)::citext ORDER BY created_at, id
                        )
                    )
                    UPDATE vocabulary.vocab_cards AS card
                    SET meaning = variants.retained_meaning
                    FROM variants
                    WHERE card.id = variants.id AND variants.id = variants.keep_id
                        AND card.meaning IS NULL AND variants.retained_meaning IS NOT NULL;
                END IF;
            END $preserve$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A preserved meaning is legitimate card data and cannot be safely undone.
    }
}
