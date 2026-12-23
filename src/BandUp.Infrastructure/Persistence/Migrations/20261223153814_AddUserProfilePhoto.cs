using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserProfilePhoto : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "photo_id",
                schema: "identity",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_users_photo_id",
                schema: "identity",
                table: "users",
                column: "photo_id");

            migrationBuilder.AddForeignKey(
                name: "fk_users_images_photo_id",
                schema: "identity",
                table: "users",
                column: "photo_id",
                principalSchema: "media",
                principalTable: "images",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_users_images_photo_id",
                schema: "identity",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_users_photo_id",
                schema: "identity",
                table: "users");

            migrationBuilder.DropColumn(
                name: "photo_id",
                schema: "identity",
                table: "users");
        }
    }
}
