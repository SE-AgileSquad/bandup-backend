using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrainerLessonPractice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "paraphrase_trainer_sessions_mode_check",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions");

            migrationBuilder.AddColumn<Guid>(
                name: "lesson_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_trainer_sessions_lesson_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions",
                column: "lesson_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_trainer_sessions_lesson",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions",
                sql: "(mode = 'LessonPractice') = (lesson_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "paraphrase_trainer_sessions_mode_check",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions",
                sql: "mode IN ('DueReviews', 'ReadingMistakes', 'GeneralPractice', 'LessonPractice')");

            migrationBuilder.AddForeignKey(
                name: "fk_paraphrase_trainer_sessions_lessons_lesson_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions",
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
                name: "fk_paraphrase_trainer_sessions_lessons_lesson_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions");

            migrationBuilder.DropIndex(
                name: "ix_paraphrase_trainer_sessions_lesson_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_trainer_sessions_lesson",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions");

            migrationBuilder.DropCheckConstraint(
                name: "paraphrase_trainer_sessions_mode_check",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions");

            migrationBuilder.DropColumn(
                name: "lesson_id",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions");

            migrationBuilder.AddCheckConstraint(
                name: "paraphrase_trainer_sessions_mode_check",
                schema: "vocabulary",
                table: "paraphrase_trainer_sessions",
                sql: "mode IN ('DueReviews', 'ReadingMistakes', 'GeneralPractice')");
        }
    }
}
