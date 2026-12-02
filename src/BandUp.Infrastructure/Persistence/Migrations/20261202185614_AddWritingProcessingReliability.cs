using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWritingProcessingReliability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "next_processing_attempt_at",
                schema: "writing",
                table: "writing_submissions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "processing_attempts",
                schema: "writing",
                table: "writing_submissions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "processing_deadline",
                schema: "writing",
                table: "writing_submissions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "processing_lease_expires_at",
                schema: "writing",
                table: "writing_submissions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "processing_lease_id",
                schema: "writing",
                table: "writing_submissions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_writing_submissions_next_processing_attempt_at_id",
                schema: "writing",
                table: "writing_submissions",
                columns: new[] { "next_processing_attempt_at", "id" },
                filter: "status = 'Processing' AND next_processing_attempt_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_writing_submissions_processing_lease_expires_at_id",
                schema: "writing",
                table: "writing_submissions",
                columns: new[] { "processing_lease_expires_at", "id" },
                filter: "status = 'Processing' AND processing_lease_expires_at IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "writing_submission_processing_budget",
                schema: "writing",
                table: "writing_submissions",
                sql: "(processing_attempts = 0 AND processing_deadline IS NULL)\nOR (processing_attempts > 0 AND started_at IS NOT NULL\n    AND processing_deadline IS NOT NULL AND processing_deadline > started_at)");

            migrationBuilder.AddCheckConstraint(
                name: "writing_submission_processing_ownership",
                schema: "writing",
                table: "writing_submissions",
                sql: "(processing_lease_id IS NULL) = (processing_lease_expires_at IS NULL)\nAND (\n    (processing_lease_id IS NULL AND next_processing_attempt_at IS NULL\n        AND (status <> 'Processing' OR processing_deadline IS NULL))\n    OR (status = 'Processing' AND processing_deadline IS NOT NULL AND (\n        (processing_lease_id IS NOT NULL\n            AND processing_lease_id <> '00000000-0000-0000-0000-000000000000'\n            AND processing_lease_expires_at > started_at\n            AND processing_lease_expires_at <= processing_deadline\n            AND next_processing_attempt_at IS NULL)\n        OR (processing_lease_id IS NULL AND next_processing_attempt_at IS NOT NULL\n            AND next_processing_attempt_at > started_at\n            AND next_processing_attempt_at < processing_deadline)\n    ))\n)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_writing_submissions_next_processing_attempt_at_id",
                schema: "writing",
                table: "writing_submissions");

            migrationBuilder.DropIndex(
                name: "ix_writing_submissions_processing_lease_expires_at_id",
                schema: "writing",
                table: "writing_submissions");

            migrationBuilder.DropCheckConstraint(
                name: "writing_submission_processing_budget",
                schema: "writing",
                table: "writing_submissions");

            migrationBuilder.DropCheckConstraint(
                name: "writing_submission_processing_ownership",
                schema: "writing",
                table: "writing_submissions");

            migrationBuilder.DropColumn(
                name: "next_processing_attempt_at",
                schema: "writing",
                table: "writing_submissions");

            migrationBuilder.DropColumn(
                name: "processing_attempts",
                schema: "writing",
                table: "writing_submissions");

            migrationBuilder.DropColumn(
                name: "processing_deadline",
                schema: "writing",
                table: "writing_submissions");

            migrationBuilder.DropColumn(
                name: "processing_lease_expires_at",
                schema: "writing",
                table: "writing_submissions");

            migrationBuilder.DropColumn(
                name: "processing_lease_id",
                schema: "writing",
                table: "writing_submissions");
        }
    }
}
