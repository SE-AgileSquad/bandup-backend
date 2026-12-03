using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStudyActivityTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "study_activity_heartbeats",
                schema: "learning",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    area = table.Column<string>(type: "text", nullable: false),
                    observed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    active_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_study_activity_heartbeats", x => new { x.user_id, x.session_id, x.sequence });
                    table.CheckConstraint("study_activity_heartbeats_area_check", "area IN ('Reading', 'Lesson', 'Vocabulary')");
                    table.CheckConstraint("study_activity_interval_check", "active_from IS NULL OR active_from < observed_at");
                    table.CheckConstraint("study_activity_sequence_check", "sequence > 0");
                    table.ForeignKey(
                        name: "fk_study_activity_heartbeats_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_study_activity_heartbeats_user_id_observed_at",
                schema: "learning",
                table: "study_activity_heartbeats",
                columns: new[] { "user_id", "observed_at" },
                filter: "active_from IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "study_activity_heartbeats",
                schema: "learning");
        }
    }
}
