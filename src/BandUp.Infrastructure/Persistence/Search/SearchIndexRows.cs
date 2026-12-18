using BandUp.Application.Features.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;
using Pgvector;

namespace BandUp.Infrastructure.Persistence.Search;

internal sealed class IndexedSourceRow
{
    public Guid Id { get; init; }
    public SearchSourceKind SourceKind { get; init; }
    public Guid SourceId { get; init; }
    public int? SourceRevision { get; init; }
    public string ContentFingerprint { get; init; } = null!;
    public string Model { get; init; } = null!;
    public string ModelRevision { get; init; } = null!;
    public string EncoderVersion { get; init; } = null!;
    public string ChunkerVersion { get; init; } = null!;
    public DateTimeOffset IndexedAt { get; init; }

    internal SearchIndexVersion Version => new(Model, ModelRevision, EncoderVersion, ChunkerVersion);
}

internal sealed class SearchChunkRow
{
    public Guid Id { get; init; }
    public Guid IndexedSourceId { get; init; }
    public int Ordinal { get; init; }
    public string Text { get; init; } = null!;
    public Vector Embedding { get; init; } = null!;
    public NpgsqlTsVector SearchText { get; private set; } = null!;
    public int TokenCount { get; init; }
    public SearchCitationField CitationField { get; init; }
    public Guid? ExampleId { get; init; }
    public int CitationStart { get; init; }
    public int CitationLength { get; init; }
}

internal sealed class IndexedSourceConfiguration : IEntityTypeConfiguration<IndexedSourceRow>
{
    internal const string Schema = "search";

    public void Configure(EntityTypeBuilder<IndexedSourceRow> builder)
    {
        builder.ToTable("indexed_sources", Schema, table =>
        {
            table.HasCheckConstraint("indexed_sources_source_shape",
                "source_id <> '00000000-0000-0000-0000-000000000000' AND "
                + "((source_kind = 'ReadingPassage' AND source_revision IS NOT NULL AND source_revision > 0) "
                + "OR (source_kind = 'Lesson' AND source_revision IS NULL))");
            table.HasCheckConstraint("indexed_sources_fingerprint", "content_fingerprint ~ '^[0-9a-f]{64}$'");
            table.HasCheckConstraint("indexed_sources_version_required",
                "btrim(model) <> '' AND btrim(model_revision) <> '' AND btrim(encoder_version) <> '' AND btrim(chunker_version) <> ''");
        });
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.SourceKind).HasConversion<string>();
        builder.Property(row => row.IndexedAt).HasColumnType("timestamptz");
        builder.Property(row => row.ContentFingerprint).HasMaxLength(64);
        builder.HasIndex(row => new { row.SourceKind, row.SourceId }).IsUnique();
        builder.HasIndex(row => new { row.Model, row.ModelRevision, row.EncoderVersion, row.ChunkerVersion })
            .HasDatabaseName("ix_indexed_sources_processing_version");
    }
}

internal sealed class SearchChunkConfiguration : IEntityTypeConfiguration<SearchChunkRow>
{
    public void Configure(EntityTypeBuilder<SearchChunkRow> builder)
    {
        builder.ToTable("search_chunks", IndexedSourceConfiguration.Schema, table =>
        {
            table.HasCheckConstraint("search_chunks_content", "ordinal >= 0 AND token_count BETWEEN 2 AND 220 AND btrim(text) <> ''");
            table.HasCheckConstraint("search_chunks_citation_shape",
                "citation_start >= 0 AND citation_length > 0 AND "
                + "((citation_field IN ('Title', 'Body') AND example_id IS NULL) OR "
                + "(citation_field = 'Example' AND example_id IS NOT NULL "
                + "AND example_id <> '00000000-0000-0000-0000-000000000000'))");
            table.HasCheckConstraint("search_chunks_nonzero_embedding", "vector_norm(embedding) > 0");
        });
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
        builder.Property(row => row.CitationField).HasConversion<string>();
        builder.Property(row => row.Embedding).HasColumnType("vector(384)");
        builder.Property(row => row.SearchText)
            .HasComputedColumnSql("to_tsvector('pg_catalog.english'::regconfig, text)", stored: true);
        builder.HasIndex(row => row.SearchText).HasMethod("gin");
        builder.HasIndex(row => new { row.IndexedSourceId, row.Ordinal }).IsUnique();
        builder.HasOne<IndexedSourceRow>().WithMany().HasForeignKey(row => row.IndexedSourceId).OnDelete(DeleteBehavior.Cascade);
    }
}
