using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReadingMatchingHeadings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "questions_type_check",
                schema: "content",
                table: "questions");

            migrationBuilder.DropCheckConstraint(
                name: "lessons_question_type_check",
                schema: "learning",
                table: "lessons");

            migrationBuilder.DropCheckConstraint(
                name: "lesson_map_question_type_check",
                schema: "learning",
                table: "lesson_map");

            migrationBuilder.AddColumn<string>(
                name: "heading_layout",
                schema: "content",
                table: "passages",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "questions_type_check",
                schema: "content",
                table: "questions",
                sql: "type IN ('TrueFalseNotGiven', 'SentenceCompletion', 'SingleChoice', 'ShortAnswer', 'MatchingHeadings')");

            migrationBuilder.AddCheckConstraint(
                name: "lessons_question_type_check",
                schema: "learning",
                table: "lessons",
                sql: "question_type IN ('TrueFalseNotGiven', 'SentenceCompletion', 'SingleChoice', 'ShortAnswer', 'MatchingHeadings')");

            migrationBuilder.AddCheckConstraint(
                name: "lesson_map_question_type_check",
                schema: "learning",
                table: "lesson_map",
                sql: "question_type IN ('TrueFalseNotGiven', 'SentenceCompletion', 'SingleChoice', 'ShortAnswer', 'MatchingHeadings')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE content.passages IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM content.passages WHERE heading_layout IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot downgrade with persisted Reading heading layouts. Keep the migration applied and deploy a forward fix.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "questions_type_check",
                schema: "content",
                table: "questions");

            migrationBuilder.DropCheckConstraint(
                name: "lessons_question_type_check",
                schema: "learning",
                table: "lessons");

            migrationBuilder.DropCheckConstraint(
                name: "lesson_map_question_type_check",
                schema: "learning",
                table: "lesson_map");

            migrationBuilder.DropColumn(
                name: "heading_layout",
                schema: "content",
                table: "passages");

            migrationBuilder.AddCheckConstraint(
                name: "questions_type_check",
                schema: "content",
                table: "questions",
                sql: "type IN ('TrueFalseNotGiven', 'SentenceCompletion', 'SingleChoice', 'ShortAnswer')");

            migrationBuilder.AddCheckConstraint(
                name: "lessons_question_type_check",
                schema: "learning",
                table: "lessons",
                sql: "question_type IN ('TrueFalseNotGiven', 'SentenceCompletion', 'SingleChoice', 'ShortAnswer')");

            migrationBuilder.AddCheckConstraint(
                name: "lesson_map_question_type_check",
                schema: "learning",
                table: "lesson_map",
                sql: "question_type IN ('TrueFalseNotGiven', 'SentenceCompletion', 'SingleChoice', 'ShortAnswer')");
        }
    }
}
