using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddQuestionLessonLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "lesson_id",
                schema: "content",
                table: "questions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_questions_lesson_id",
                schema: "content",
                table: "questions",
                column: "lesson_id");

            migrationBuilder.AddForeignKey(
                name: "fk_questions_lessons_lesson_id",
                schema: "content",
                table: "questions",
                column: "lesson_id",
                principalSchema: "learning",
                principalTable: "lessons",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_questions_lessons_lesson_id",
                schema: "content",
                table: "questions");

            migrationBuilder.DropIndex(
                name: "ix_questions_lesson_id",
                schema: "content",
                table: "questions");

            migrationBuilder.DropColumn(
                name: "lesson_id",
                schema: "content",
                table: "questions");
        }
    }
}
