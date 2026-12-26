using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddListeningQuestionTypeBreakdown : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "single_choice_correct_count",
                schema: "listening",
                table: "attempts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "single_choice_question_count",
                schema: "listening",
                table: "attempts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "listening_attempts_type_counts_check",
                schema: "listening",
                table: "attempts",
                sql: "(single_choice_question_count IS NULL AND single_choice_correct_count IS NULL)\nOR (status = 'Submitted' AND single_choice_question_count IS NOT NULL AND single_choice_correct_count IS NOT NULL\n    AND single_choice_question_count BETWEEN 0 AND 10\n    AND single_choice_correct_count BETWEEN 0 AND single_choice_question_count\n    AND (correct_count - single_choice_correct_count) BETWEEN 0 AND (10 - single_choice_question_count))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "listening_attempts_type_counts_check",
                schema: "listening",
                table: "attempts");

            migrationBuilder.DropColumn(
                name: "single_choice_correct_count",
                schema: "listening",
                table: "attempts");

            migrationBuilder.DropColumn(
                name: "single_choice_question_count",
                schema: "listening",
                table: "attempts");
        }
    }
}
