using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LinkUserCardsToVocabularyCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_vocab_cards_user_id_word",
                schema: "vocabulary",
                table: "vocab_cards");

            migrationBuilder.AddColumn<Guid>(
                name: "vocabulary_id",
                schema: "vocabulary",
                table: "vocab_cards",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "item_type",
                schema: "vocabulary",
                table: "review_events",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_vocab_cards_user_id_vocabulary_id",
                schema: "vocabulary",
                table: "vocab_cards",
                columns: new[] { "user_id", "vocabulary_id" },
                unique: true,
                filter: "vocabulary_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_vocab_cards_user_id_word",
                schema: "vocabulary",
                table: "vocab_cards",
                columns: new[] { "user_id", "word" },
                unique: true,
                filter: "vocabulary_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_vocab_cards_vocabulary_id",
                schema: "vocabulary",
                table: "vocab_cards",
                column: "vocabulary_id");

            migrationBuilder.AddForeignKey(
                name: "fk_vocab_cards_words_vocabulary_id",
                schema: "vocabulary",
                table: "vocab_cards",
                column: "vocabulary_id",
                principalSchema: "vocabulary",
                principalTable: "words",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
            // Keep historical event identity and snapshots intact. Deleted targets cannot be
            // classified reliably, so they remain null instead of being guessed as word reviews.
            migrationBuilder.Sql("""
                UPDATE vocabulary.review_events AS event
                SET item_type = review.item_type
                FROM vocabulary.review_items AS review
                WHERE event.review_item_id = review.id;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_vocab_cards_words_vocabulary_id",
                schema: "vocabulary",
                table: "vocab_cards");

            migrationBuilder.DropIndex(
                name: "ix_vocab_cards_user_id_vocabulary_id",
                schema: "vocabulary",
                table: "vocab_cards");

            migrationBuilder.DropIndex(
                name: "ix_vocab_cards_user_id_word",
                schema: "vocabulary",
                table: "vocab_cards");

            migrationBuilder.DropIndex(
                name: "ix_vocab_cards_vocabulary_id",
                schema: "vocabulary",
                table: "vocab_cards");

            migrationBuilder.DropColumn(
                name: "vocabulary_id",
                schema: "vocabulary",
                table: "vocab_cards");

            migrationBuilder.DropColumn(
                name: "item_type",
                schema: "vocabulary",
                table: "review_events");

            migrationBuilder.CreateIndex(
                name: "ix_vocab_cards_user_id_word",
                schema: "vocabulary",
                table: "vocab_cards",
                columns: new[] { "user_id", "word" },
                unique: true);
        }
    }
}
