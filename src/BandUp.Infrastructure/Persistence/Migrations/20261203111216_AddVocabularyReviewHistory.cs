using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVocabularyReviewHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Legacy Word uniqueness was case-sensitive. Keep the oldest card/ID for each
            // trimmed, case-insensitive expression, and retain the most recently reviewed
            // schedule before deleting duplicate cards (their redundant reviews cascade).
            // No historical events exist before this migration; no history is fabricated.
            migrationBuilder.Sql("""
                -- Freeze legacy writers before collecting/merging their schedules. The
                -- column/constraint changes below already require these DDL locks.
                LOCK TABLE vocabulary.vocab_cards, vocabulary.review_items IN ACCESS EXCLUSIVE MODE;

                CREATE TEMP TABLE vocab_card_merge ON COMMIT DROP AS
                SELECT id,
                    first_value(id) OVER (
                        PARTITION BY user_id, btrim(word)::citext ORDER BY created_at, id
                    ) AS keep_id
                FROM vocabulary.vocab_cards;

                -- A legacy card without a queue item can inherit the duplicate's item.
                UPDATE vocabulary.review_items AS item
                SET vocab_card_id = merge.keep_id
                FROM vocab_card_merge AS merge
                WHERE item.vocab_card_id = merge.id AND merge.id <> merge.keep_id
                    AND NOT EXISTS (
                        SELECT 1 FROM vocabulary.review_items AS existing
                        WHERE existing.vocab_card_id = merge.keep_id
                    )
                    AND item.id = (
                        SELECT candidate.id
                        FROM vocabulary.review_items AS candidate
                        JOIN vocab_card_merge AS member ON member.id = candidate.vocab_card_id
                        WHERE member.keep_id = merge.keep_id
                        ORDER BY candidate.last_reviewed_at DESC NULLS LAST, candidate.due_date, candidate.id
                        LIMIT 1
                    );

                UPDATE vocabulary.review_items AS canonical
                SET leitner_box = latest.leitner_box,
                    due_date = latest.due_date,
                    streak_correct = latest.streak_correct,
                    last_reviewed_at = latest.last_reviewed_at
                FROM (
                    SELECT DISTINCT ON (merge.keep_id) merge.keep_id,
                        item.leitner_box, item.due_date, item.streak_correct, item.last_reviewed_at
                    FROM vocab_card_merge AS merge
                    JOIN vocabulary.review_items AS item ON item.vocab_card_id = merge.id
                    ORDER BY merge.keep_id, item.last_reviewed_at DESC NULLS LAST, item.due_date, item.id
                ) AS latest
                WHERE canonical.vocab_card_id = latest.keep_id;

                DELETE FROM vocabulary.vocab_cards AS card
                USING vocab_card_merge AS merge
                WHERE card.id = merge.id AND merge.id <> merge.keep_id;

                UPDATE vocabulary.vocab_cards SET word = btrim(word) WHERE word <> btrim(word);
                """);

            migrationBuilder.AlterColumn<string>(
                name: "word",
                schema: "vocabulary",
                table: "vocab_cards",
                type: "citext",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "paraphrase",
                schema: "vocabulary",
                table: "vocab_cards",
                type: "text",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_review_items_user_id_id",
                schema: "vocabulary",
                table: "review_items",
                columns: new[] { "user_id", "id" });

            migrationBuilder.CreateTable(
                name: "review_events",
                schema: "vocabulary",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_correct = table.Column<bool>(type: "boolean", nullable: false),
                    reviewed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    time_zone_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    leitner_box = table.Column<int>(type: "integer", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    streak_correct = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_review_events", x => x.id);
                    table.CheckConstraint("review_events_box_check", "leitner_box BETWEEN 1 AND 5");
                    table.CheckConstraint("review_events_streak_check", "streak_correct >= 0");
                    table.ForeignKey(
                        name: "fk_review_events_review_items_user_id_review_item_id",
                        columns: x => new { x.user_id, x.review_item_id },
                        principalSchema: "vocabulary",
                        principalTable: "review_items",
                        principalColumns: new[] { "user_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_review_events_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_review_events_user_id_idempotency_key",
                schema: "vocabulary",
                table: "review_events",
                columns: new[] { "user_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_review_events_user_id_review_item_id",
                schema: "vocabulary",
                table: "review_events",
                columns: new[] { "user_id", "review_item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_review_events_user_id_reviewed_at_utc",
                schema: "vocabulary",
                table: "review_events",
                columns: new[] { "user_id", "reviewed_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "review_events",
                schema: "vocabulary");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_review_items_user_id_id",
                schema: "vocabulary",
                table: "review_items");

            migrationBuilder.DropColumn(
                name: "paraphrase",
                schema: "vocabulary",
                table: "vocab_cards");

            migrationBuilder.AlterColumn<string>(
                name: "word",
                schema: "vocabulary",
                table: "vocab_cards",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "citext");
        }
    }
}
