using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddParaphraseExerciseMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "distractor_one",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "distractor_two",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "exercise_explanation",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "lesson_id",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "trainer_approved_at",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "trainer_approved_by",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "trainer_withdrawn_at",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "trainer_withdrawn_by",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_pairs_lesson_id",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_pairs_trainer_approved_by",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                column: "trainer_approved_by");

            migrationBuilder.CreateIndex(
                name: "ix_paraphrase_pairs_trainer_withdrawn_by",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                column: "trainer_withdrawn_by");

            migrationBuilder.AddCheckConstraint(
                name: "ck_paraphrase_pairs_exercise_fields",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                sql: "(distractor_one IS NULL AND distractor_two IS NULL AND exercise_explanation IS NULL AND lesson_id IS NULL)\nOR (distractor_one IS NOT NULL AND distractor_two IS NOT NULL AND exercise_explanation IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_paraphrase_pairs_trainer_approval",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                sql: "(trainer_approved_at IS NULL AND trainer_approved_by IS NULL)\nOR (trainer_approved_at IS NOT NULL AND trainer_approved_by IS NOT NULL\n    AND status = 'Approved' AND exercise_explanation IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_paraphrase_pairs_trainer_withdrawal",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                sql: "(trainer_withdrawn_at IS NULL AND trainer_withdrawn_by IS NULL)\nOR (trainer_withdrawn_at IS NOT NULL AND trainer_withdrawn_by IS NOT NULL\n    AND trainer_approved_at IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "fk_paraphrase_pairs_lessons_lesson_id",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                column: "lesson_id",
                principalSchema: "learning",
                principalTable: "lessons",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_paraphrase_pairs_users_trainer_approved_by",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                column: "trainer_approved_by",
                principalSchema: "identity",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_paraphrase_pairs_users_trainer_withdrawn_by",
                schema: "vocabulary",
                table: "paraphrase_pairs",
                column: "trainer_withdrawn_by",
                principalSchema: "identity",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_paraphrase_pairs_lessons_lesson_id",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropForeignKey(
                name: "fk_paraphrase_pairs_users_trainer_approved_by",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropForeignKey(
                name: "fk_paraphrase_pairs_users_trainer_withdrawn_by",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropIndex(
                name: "ix_paraphrase_pairs_lesson_id",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropIndex(
                name: "ix_paraphrase_pairs_trainer_approved_by",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropIndex(
                name: "ix_paraphrase_pairs_trainer_withdrawn_by",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_paraphrase_pairs_exercise_fields",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_paraphrase_pairs_trainer_approval",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_paraphrase_pairs_trainer_withdrawal",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropColumn(
                name: "distractor_one",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropColumn(
                name: "distractor_two",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropColumn(
                name: "exercise_explanation",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropColumn(
                name: "lesson_id",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropColumn(
                name: "trainer_approved_at",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropColumn(
                name: "trainer_approved_by",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropColumn(
                name: "trainer_withdrawn_at",
                schema: "vocabulary",
                table: "paraphrase_pairs");

            migrationBuilder.DropColumn(
                name: "trainer_withdrawn_by",
                schema: "vocabulary",
                table: "paraphrase_pairs");
        }
    }
}
