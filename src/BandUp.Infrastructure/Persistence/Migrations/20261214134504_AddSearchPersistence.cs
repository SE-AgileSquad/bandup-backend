using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;
using Pgvector;

#nullable disable

namespace BandUp.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSearchPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "search");

            migrationBuilder.CreateTable(
                name: "indexed_sources",
                schema: "search",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_kind = table.Column<string>(type: "text", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_revision = table.Column<int>(type: "integer", nullable: true),
                    content_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    model = table.Column<string>(type: "text", nullable: false),
                    model_revision = table.Column<string>(type: "text", nullable: false),
                    encoder_version = table.Column<string>(type: "text", nullable: false),
                    chunker_version = table.Column<string>(type: "text", nullable: false),
                    indexed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_indexed_sources", x => x.id);
                    table.CheckConstraint("indexed_sources_fingerprint", "content_fingerprint ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("indexed_sources_source_shape", "source_id <> '00000000-0000-0000-0000-000000000000' AND ((source_kind = 'ReadingPassage' AND source_revision IS NOT NULL AND source_revision > 0) OR (source_kind = 'Lesson' AND source_revision IS NULL))");
                    table.CheckConstraint("indexed_sources_version_required", "btrim(model) <> '' AND btrim(model_revision) <> '' AND btrim(encoder_version) <> '' AND btrim(chunker_version) <> ''");
                });

            migrationBuilder.CreateTable(
                name: "search_chunks",
                schema: "search",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    indexed_source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    text = table.Column<string>(type: "text", nullable: false),
                    embedding = table.Column<Vector>(type: "vector(384)", nullable: false),
                    search_text = table.Column<NpgsqlTsVector>(type: "tsvector", nullable: false, computedColumnSql: "to_tsvector('pg_catalog.english'::regconfig, text)", stored: true),
                    token_count = table.Column<int>(type: "integer", nullable: false),
                    citation_field = table.Column<string>(type: "text", nullable: false),
                    example_id = table.Column<Guid>(type: "uuid", nullable: true),
                    citation_start = table.Column<int>(type: "integer", nullable: false),
                    citation_length = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_search_chunks", x => x.id);
                    table.CheckConstraint("search_chunks_citation_shape", "citation_start >= 0 AND citation_length > 0 AND ((citation_field IN ('Title', 'Body') AND example_id IS NULL) OR (citation_field = 'Example' AND example_id IS NOT NULL AND example_id <> '00000000-0000-0000-0000-000000000000'))");
                    table.CheckConstraint("search_chunks_content", "ordinal >= 0 AND token_count BETWEEN 2 AND 220 AND btrim(text) <> ''");
                    table.CheckConstraint("search_chunks_nonzero_embedding", "vector_norm(embedding) > 0");
                    table.ForeignKey(
                        name: "fk_search_chunks_indexed_sources_indexed_source_id",
                        column: x => x.indexed_source_id,
                        principalSchema: "search",
                        principalTable: "indexed_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_indexed_sources_processing_version",
                schema: "search",
                table: "indexed_sources",
                columns: new[] { "model", "model_revision", "encoder_version", "chunker_version" });

            migrationBuilder.CreateIndex(
                name: "ix_indexed_sources_source_kind_source_id",
                schema: "search",
                table: "indexed_sources",
                columns: new[] { "source_kind", "source_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_search_chunks_indexed_source_id_ordinal",
                schema: "search",
                table: "search_chunks",
                columns: new[] { "indexed_source_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_search_chunks_search_text",
                schema: "search",
                table: "search_chunks",
                column: "search_text")
                .Annotation("Npgsql:IndexMethod", "gin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "search_chunks",
                schema: "search");

            migrationBuilder.DropTable(
                name: "indexed_sources",
                schema: "search");
        }
    }
}
