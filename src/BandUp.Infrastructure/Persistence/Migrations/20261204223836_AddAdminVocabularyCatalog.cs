using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminVocabularyCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "words",
                schema: "vocabulary",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    word = table.Column<string>(type: "citext", nullable: false),
                    paraphrase = table.Column<string>(type: "text", nullable: false),
                    context_sentence = table.Column<string>(type: "text", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_words", x => x.id);
                    table.CheckConstraint("words_context_not_blank", "length(btrim(context_sentence)) > 0");
                    table.CheckConstraint("words_paraphrase_not_blank", "length(btrim(paraphrase)) > 0");
                    table.CheckConstraint("words_word_not_blank", "length(btrim(word::text)) > 0");
                });

            migrationBuilder.CreateTable(
                name: "question_vocabulary",
                schema: "content",
                columns: table => new
                {
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vocabulary_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_question_vocabulary", x => new { x.question_id, x.vocabulary_id });
                    table.ForeignKey(
                        name: "fk_question_vocabulary_questions_question_id",
                        column: x => x.question_id,
                        principalSchema: "content",
                        principalTable: "questions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_question_vocabulary_words_vocabulary_id",
                        column: x => x.vocabulary_id,
                        principalSchema: "vocabulary",
                        principalTable: "words",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_question_vocabulary_vocabulary_id",
                schema: "content",
                table: "question_vocabulary",
                column: "vocabulary_id");

            migrationBuilder.CreateIndex(
                name: "ix_words_word",
                schema: "vocabulary",
                table: "words",
                column: "word",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "question_vocabulary",
                schema: "content");

            migrationBuilder.DropTable(
                name: "words",
                schema: "vocabulary");
        }
    }
}
