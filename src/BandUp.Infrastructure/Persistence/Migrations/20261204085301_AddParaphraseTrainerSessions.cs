using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddParaphraseTrainerSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "paraphrase_trainer_sessions",
                schema: "vocabulary",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mode = table.Column<string>(type: "text", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_paraphrase_trainer_sessions", x => x.id);
                    table.CheckConstraint("ck_trainer_sessions_attempt", "(mode = 'ReadingMistakes') = (attempt_id IS NOT NULL)");
                    table.CheckConstraint("ck_trainer_sessions_expiry", "expires_at > created_at");
                    table.CheckConstraint("paraphrase_trainer_sessions_mode_check", "mode IN ('DueReviews', 'ReadingMistakes', 'GeneralPractice')");
                    table.ForeignKey(
                        name: "fk_paraphrase_trainer_sessions_attempts_attempt_id",
                        column: x => x.attempt_id,
                        principalSchema: "exams",
                        principalTable: "attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_paraphrase_trainer_sessions_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "paraphrase_trainer_exercises",
                schema: "vocabulary",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    paraphrase_pair_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    correct_option_id = table.Column<Guid>(type: "uuid", nullable: false),
                    first_distractor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    second_distractor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    initial_review = table.Column<bool>(type: "boolean", nullable: false),
                    expected_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    selected_option_id = table.Column<Guid>(type: "uuid", nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    answered_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    next_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                    leitner_box_after = table.Column<int>(type: "integer", nullable: true),
                    streak_correct_after = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_paraphrase_trainer_exercises", x => x.id);
                    table.CheckConstraint("ck_trainer_exercises_answer", "(answered_at IS NULL AND selected_option_id IS NULL AND idempotency_key IS NULL)\nOR (answered_at IS NOT NULL AND idempotency_key IS NOT NULL AND selected_option_id IS NOT NULL\n    AND selected_option_id IN (correct_option_id, first_distractor_id, second_distractor_id))");
                    table.CheckConstraint("ck_trainer_exercises_opportunity", "NOT initial_review OR expected_due_date IS NULL");
                    table.CheckConstraint("ck_trainer_exercises_options", "correct_option_id <> first_distractor_id AND correct_option_id <> second_distractor_id\nAND first_distractor_id <> second_distractor_id");
                    table.CheckConstraint("ck_trainer_exercises_position", "position BETWEEN 1 AND 5");
                    table.CheckConstraint("ck_trainer_exercises_schedule", "(next_due_date IS NULL AND leitner_box_after IS NULL AND streak_correct_after IS NULL)\nOR (answered_at IS NOT NULL AND next_due_date IS NOT NULL AND leitner_box_after IS NOT NULL\n    AND streak_correct_after IS NOT NULL AND leitner_box_after BETWEEN 1 AND 5\n    AND streak_correct_after >= 0)");
                    table.ForeignKey(
                        name: "fk_paraphrase_trainer_exercises_paraphrase_pairs_paraphrase_pa~",
                        column: x => x.paraphrase_pair_id,
                        principalSchema: "vocabulary",
                        principalTable: "paraphrase_pairs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_paraphrase_trainer_exercises_paraphrase_trainer_sessions_se~",
                        column: x => x.session_id,
                        principalSchema: "vocabulary",
                        principalTable: "paraphrase_trainer_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_trainer_exercises_paraphrase_pair_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_exercises",
                column: "paraphrase_pair_id");

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_trainer_exercises_session_id_idempotency_key",
                schema: "vocabulary",
                table: "paraphrase_trainer_exercises",
                columns: new[] { "session_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_trainer_exercises_session_id_paraphrase_pair_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_exercises",
                columns: new[] { "session_id", "paraphrase_pair_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_trainer_exercises_session_id_position",
                schema: "vocabulary",
                table: "paraphrase_trainer_exercises",
                columns: new[] { "session_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_trainer_sessions_attempt_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions",
                column: "attempt_id");

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_trainer_sessions_user_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "paraphrase_trainer_exercises",
                schema: "vocabulary");

            migrationBuilder.DropTable(
                name: "paraphrase_trainer_sessions",
                schema: "vocabulary");
        }
    }
}
