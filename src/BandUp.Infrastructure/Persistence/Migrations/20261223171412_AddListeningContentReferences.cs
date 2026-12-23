using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddListeningContentReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Stop safely at the content-schema milestone if an older learner prototype
            // persisted attempts against a fixture rather than real recording rows.
            migrationBuilder.Sql("""
                DO $$ BEGIN
                  IF EXISTS (SELECT 1 FROM listening.attempts a
                    LEFT JOIN listening.recordings r ON r.id = a.recording_version_id AND r.recording_id = a.recording_id
                    LEFT JOIN listening.audio_assets audio ON audio.id = a.audio_asset_id
                    WHERE r.id IS NULL OR audio.id IS NULL)
                  OR EXISTS (SELECT 1 FROM listening.attempt_answers a
                    LEFT JOIN listening.questions q ON q.id = a.answer_slot_id AND q.recording_version_id = a.recording_version_id
                    WHERE q.id IS NULL) THEN
                    RAISE EXCEPTION 'Listening prototype attempts have no matching persisted content. Import their exact recording versions, audio assets and question slots after AddListeningAdminContent, then retry AddListeningContentReferences. No attempt data has been deleted.';
                  END IF;
                END $$;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_attempts_audio_asset_id",
                schema: "listening",
                table: "attempts",
                column: "audio_asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_attempts_recording_version_id_recording_id",
                schema: "listening",
                table: "attempts",
                columns: new[] { "recording_version_id", "recording_id" });

            migrationBuilder.CreateIndex(
                name: "ix_attempt_answers_recording_version_id_answer_slot_id",
                schema: "listening",
                table: "attempt_answers",
                columns: new[] { "recording_version_id", "answer_slot_id" });

            migrationBuilder.AddForeignKey(
                name: "fk_attempt_answers_questions_recording_version_id_answer_slot_~",
                schema: "listening",
                table: "attempt_answers",
                columns: new[] { "recording_version_id", "answer_slot_id" },
                principalSchema: "listening",
                principalTable: "questions",
                principalColumns: new[] { "recording_version_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_attempts_audio_assets_audio_asset_id",
                schema: "listening",
                table: "attempts",
                column: "audio_asset_id",
                principalSchema: "listening",
                principalTable: "audio_assets",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_attempts_recordings_recording_version_id_recording_id",
                schema: "listening",
                table: "attempts",
                columns: new[] { "recording_version_id", "recording_id" },
                principalSchema: "listening",
                principalTable: "recordings",
                principalColumns: new[] { "id", "recording_id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_attempt_answers_questions_recording_version_id_answer_slot_~",
                schema: "listening",
                table: "attempt_answers");

            migrationBuilder.DropForeignKey(
                name: "fk_attempts_audio_assets_audio_asset_id",
                schema: "listening",
                table: "attempts");

            migrationBuilder.DropForeignKey(
                name: "fk_attempts_recordings_recording_version_id_recording_id",
                schema: "listening",
                table: "attempts");

            migrationBuilder.DropIndex(
                name: "ix_attempts_audio_asset_id",
                schema: "listening",
                table: "attempts");

            migrationBuilder.DropIndex(
                name: "ix_attempts_recording_version_id_recording_id",
                schema: "listening",
                table: "attempts");

            migrationBuilder.DropIndex(
                name: "ix_attempt_answers_recording_version_id_answer_slot_id",
                schema: "listening",
                table: "attempt_answers");
        }
    }
}
