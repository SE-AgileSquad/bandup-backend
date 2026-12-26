using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddListeningLearnerAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "listening");

            migrationBuilder.CreateTable(
                name: "attempts",
                schema: "listening",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recording_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recording_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "text", nullable: false),
                    part = table.Column<int>(type: "integer", nullable: false),
                    audio_asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    duration_ms = table.Column<int>(type: "integer", nullable: false),
                    prepared_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    deadline_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    submission_reason = table.Column<string>(type: "text", nullable: true),
                    correct_count = table.Column<int>(type: "integer", nullable: false),
                    incorrect_count = table.Column<int>(type: "integer", nullable: false),
                    unanswered_count = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listening_attempts", x => x.id);
                    table.UniqueConstraint("ak_listening_attempts_id_recording_version_id", x => new { x.id, x.recording_version_id });
                    table.CheckConstraint("listening_attempts_count_check", "correct_count >= 0 AND incorrect_count >= 0 AND unanswered_count >= 0");
                    table.CheckConstraint("listening_attempts_duration_check", "duration_ms BETWEEN 1 AND 900000");
                    table.CheckConstraint("listening_attempts_lifecycle_check", "(status = 'Ready' AND started_at IS NULL AND deadline_at IS NULL\n    AND submitted_at IS NULL AND submission_reason IS NULL\n    AND correct_count = 0 AND incorrect_count = 0 AND unanswered_count = 0)\nOR (status IN ('InProgress', 'Submitted') AND started_at IS NOT NULL AND deadline_at IS NOT NULL\n    AND started_at >= prepared_at AND deadline_at >= started_at + duration_ms * interval '1 millisecond'\n    AND ((status = 'InProgress' AND submitted_at IS NULL AND submission_reason IS NULL\n            AND correct_count = 0 AND incorrect_count = 0 AND unanswered_count = 0)\n        OR (status = 'Submitted' AND submitted_at IS NOT NULL AND submission_reason IS NOT NULL\n            AND submitted_at >= started_at AND correct_count + incorrect_count + unanswered_count = 10\n            AND ((submission_reason = 'Manual' AND submitted_at < deadline_at)\n                OR (submission_reason = 'Deadline' AND submitted_at >= deadline_at)))))");
                    table.CheckConstraint("listening_attempts_part_check", "part BETWEEN 1 AND 4");
                    table.CheckConstraint("listening_attempts_status_check", "status IN ('Ready', 'InProgress', 'Submitted')");
                    table.CheckConstraint("listening_attempts_submission_reason_check", "submission_reason IN ('Manual', 'Deadline')");
                    table.CheckConstraint("listening_attempts_title_check", "length(btrim(title)) > 0");
                    table.ForeignKey(
                        name: "fk_listening_attempts_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "attempt_answers",
                schema: "listening",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recording_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    answer_slot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    selected_option_id = table.Column<Guid>(type: "uuid", nullable: true),
                    text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    outcome = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_listening_attempt_answers", x => x.id);
                    table.CheckConstraint("listening_attempt_answers_option_check", "selected_option_id IS NULL OR selected_option_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("listening_attempt_answers_outcome_check", "outcome IN ('Correct', 'Incorrect', 'Unanswered')");
                    table.CheckConstraint("listening_attempt_answers_shape_check", "(((selected_option_id IS NOT NULL AND text IS NULL)\n    OR (selected_option_id IS NULL AND text IS NOT NULL AND length(btrim(text)) > 0))\n    AND (outcome IS NULL OR outcome IN ('Correct', 'Incorrect')))\nOR (selected_option_id IS NULL AND text IS NULL AND outcome IS NOT NULL AND outcome = 'Unanswered')");
                    table.CheckConstraint("listening_attempt_answers_slot_check", "answer_slot_id <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.ForeignKey(
                        name: "fk_listening_attempt_answers_attempt_version",
                        columns: x => new { x.attempt_id, x.recording_version_id },
                        principalSchema: "listening",
                        principalTable: "attempts",
                        principalColumns: new[] { "id", "recording_version_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_listening_attempt_answers_attempt_version",
                schema: "listening",
                table: "attempt_answers",
                columns: new[] { "attempt_id", "recording_version_id" });

            migrationBuilder.CreateIndex(
                name: "ux_listening_attempt_answers_attempt_slot",
                schema: "listening",
                table: "attempt_answers",
                columns: new[] { "attempt_id", "answer_slot_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_listening_attempts_user_prepared",
                schema: "listening",
                table: "attempts",
                columns: new[] { "user_id", "prepared_at", "id" },
                descending: new[] { false, true, true });

            migrationBuilder.CreateIndex(
                name: "ix_listening_attempts_user_version_prepared",
                schema: "listening",
                table: "attempts",
                columns: new[] { "user_id", "recording_version_id", "prepared_at", "id" },
                descending: new[] { false, false, true, true });

            migrationBuilder.CreateIndex(
                name: "ux_listening_attempts_user_version_open",
                schema: "listening",
                table: "attempts",
                columns: new[] { "user_id", "recording_version_id" },
                unique: true,
                filter: "status IN ('Ready', 'InProgress')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "attempt_answers",
                schema: "listening");

            migrationBuilder.DropTable(
                name: "attempts",
                schema: "listening");
        }
    }
}
