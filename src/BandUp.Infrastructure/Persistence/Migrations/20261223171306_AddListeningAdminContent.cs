using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddListeningAdminContent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audio_assets",
                schema: "listening",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_key = table.Column<string>(type: "text", nullable: false),
                    format = table.Column<string>(type: "text", nullable: false),
                    content_type = table.Column<string>(type: "text", nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    duration_ms = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    uploaded_by = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audio_assets", x => x.id);
                    table.CheckConstraint("listening_audio_ready_check", "status <> 'Ready' OR (duration_ms BETWEEN 1 AND 900000 AND size_bytes BETWEEN 1 AND 30000000 AND format IN ('mp3', 'm4a'))");
                    table.CheckConstraint("listening_audio_status_check", "status IN ('Processing', 'Ready', 'Failed')");
                    table.ForeignKey(
                        name: "fk_audio_assets_users_uploaded_by",
                        column: x => x.uploaded_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "recordings",
                schema: "listening",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    recording_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    part = table.Column<int>(type: "integer", nullable: false),
                    context = table.Column<string>(type: "text", nullable: true),
                    source_note = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    usage_basis = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    cover_image_id = table.Column<Guid>(type: "uuid", nullable: true),
                    audio_asset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    final_review_confirmed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_recordings", x => x.id);
                    table.UniqueConstraint("ak_listening_recording_version_identity", x => new { x.id, x.recording_id });
                    table.CheckConstraint("listening_recordings_part_check", "part BETWEEN 1 AND 4 AND version > 0");
                    table.CheckConstraint("listening_recordings_publication_check", "status = 'Draft' OR (published_at IS NOT NULL AND audio_asset_id IS NOT NULL AND final_review_confirmed)");
                    table.CheckConstraint("listening_recordings_status_check", "status IN ('Draft', 'Published', 'Archived')");
                    table.ForeignKey(
                        name: "fk_recordings_audio_assets_audio_asset_id",
                        column: x => x.audio_asset_id,
                        principalSchema: "listening",
                        principalTable: "audio_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_recordings_images_cover_image_id",
                        column: x => x.cover_image_id,
                        principalSchema: "media",
                        principalTable: "images",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_recordings_users_created_by",
                        column: x => x.created_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "questions",
                schema: "listening",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    recording_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    definition_json = table.Column<string>(type: "jsonb", nullable: false),
                    is_verified = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_questions", x => x.id);
                    table.UniqueConstraint("ak_questions_recording_version_id_id", x => new { x.recording_version_id, x.id });
                    table.CheckConstraint("listening_question_number_check", "number BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "fk_questions_recordings_recording_version_id",
                        column: x => x.recording_version_id,
                        principalSchema: "listening",
                        principalTable: "recordings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "transcript_segments",
                schema: "listening",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    recording_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order = table.Column<int>(type: "integer", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    start_ms = table.Column<int>(type: "integer", nullable: false),
                    end_ms = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transcript_segments", x => x.id);
                    table.CheckConstraint("listening_segment_range_check", "\"order\" > 0 AND start_ms >= 0 AND end_ms > start_ms AND end_ms <= 900000 AND length(btrim(text)) > 0");
                    table.ForeignKey(
                        name: "fk_transcript_segments_recordings_recording_version_id",
                        column: x => x.recording_version_id,
                        principalSchema: "listening",
                        principalTable: "recordings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audio_assets_status_created_at",
                schema: "listening",
                table: "audio_assets",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_audio_assets_storage_key",
                schema: "listening",
                table: "audio_assets",
                column: "storage_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_audio_assets_uploaded_by",
                schema: "listening",
                table: "audio_assets",
                column: "uploaded_by");

            migrationBuilder.CreateIndex(
                name: "ix_questions_recording_version_id_number",
                schema: "listening",
                table: "questions",
                columns: new[] { "recording_version_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_recordings_audio_asset_id",
                schema: "listening",
                table: "recordings",
                column: "audio_asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_recordings_cover_image_id",
                schema: "listening",
                table: "recordings",
                column: "cover_image_id");

            migrationBuilder.CreateIndex(
                name: "ix_recordings_created_by",
                schema: "listening",
                table: "recordings",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_recordings_recording_id_version",
                schema: "listening",
                table: "recordings",
                columns: new[] { "recording_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_recordings_status_updated_at",
                schema: "listening",
                table: "recordings",
                columns: new[] { "status", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ux_listening_recordings_published",
                schema: "listening",
                table: "recordings",
                column: "recording_id",
                unique: true,
                filter: "status = 'Published'");

            migrationBuilder.CreateIndex(
                name: "ix_transcript_segments_recording_version_id_order",
                schema: "listening",
                table: "transcript_segments",
                columns: new[] { "recording_version_id", "order" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "questions",
                schema: "listening");

            migrationBuilder.DropTable(
                name: "transcript_segments",
                schema: "listening");

            migrationBuilder.DropTable(
                name: "recordings",
                schema: "listening");

            migrationBuilder.DropTable(
                name: "audio_assets",
                schema: "listening");
        }
    }
}
