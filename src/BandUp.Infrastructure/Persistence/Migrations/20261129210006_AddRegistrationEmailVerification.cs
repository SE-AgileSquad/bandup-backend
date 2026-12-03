using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRegistrationEmailVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "email_verified_at",
                schema: "identity",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pending_registrations",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    verification_id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "citext", maxLength: 320, nullable: false),
                    display_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    password_hash = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    code_version = table.Column<Guid>(type: "uuid", nullable: false),
                    code_mac = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    failed_attempts = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    code_issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    code_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    invalidated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pending_registrations", x => x.id);
                    table.CheckConstraint("registration_attempts_check", "failed_attempts BETWEEN 0 AND 5");
                    table.CheckConstraint("registration_identity_check", "verification_id <> '00000000-0000-0000-0000-000000000000'::uuid AND code_version <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("registration_secrets_check", "((consumed_at IS NOT NULL OR invalidated_at IS NOT NULL) AND password_hash IS NULL AND code_mac IS NULL) OR (consumed_at IS NULL AND invalidated_at IS NULL AND password_hash IS NOT NULL AND code_mac IS NOT NULL AND length(password_hash) > 0 AND code_mac ~ '^[0-9a-f]{64}$')");
                    table.CheckConstraint("registration_terminal_times_check", "(consumed_at IS NULL OR consumed_at <= updated_at) AND (invalidated_at IS NULL OR (invalidated_at >= created_at AND invalidated_at <= updated_at))");
                    table.CheckConstraint("registration_state_check", "(consumed_at IS NULL AND user_id IS NULL) OR (consumed_at IS NOT NULL AND user_id IS NOT NULL AND consumed_at >= code_issued_at AND consumed_at < code_expires_at AND failed_attempts < 5 AND invalidated_at IS NULL)");
                    table.CheckConstraint("registration_text_check", "length(btrim(email::text)) > 0 AND email::text = btrim(email::text) AND length(btrim(display_name)) > 0");
                    table.CheckConstraint("registration_times_check", "expires_at > created_at AND code_issued_at >= created_at AND code_expires_at > code_issued_at AND code_expires_at <= expires_at AND updated_at >= code_issued_at");
                    table.ForeignKey(
                        name: "fk_pending_registrations_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pending_registrations_email",
                schema: "identity",
                table: "pending_registrations",
                column: "email");

            migrationBuilder.CreateIndex(
                name: "ix_pending_registrations_user_id",
                schema: "identity",
                table: "pending_registrations",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_pending_registrations_verification_id",
                schema: "identity",
                table: "pending_registrations",
                column: "verification_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pending_registrations",
                schema: "identity");

            migrationBuilder.DropColumn(
                name: "email_verified_at",
                schema: "identity",
                table: "users");
        }
    }
}
