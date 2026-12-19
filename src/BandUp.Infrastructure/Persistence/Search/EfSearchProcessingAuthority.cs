using BandUp.Application.Features.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Search;

internal sealed class ActiveSearchVersionRow
{
    public int Id { get; init; }
    public Guid Generation { get; init; }
    public string Model { get; init; } = null!;
    public string ModelRevision { get; init; } = null!;
    public string EncoderVersion { get; init; } = null!;
    public string ChunkerVersion { get; init; } = null!;

    internal ActiveSearchVersion Identity() => new(Generation, new(Model, ModelRevision, EncoderVersion, ChunkerVersion));
}

internal sealed class ActiveSearchVersionConfiguration : IEntityTypeConfiguration<ActiveSearchVersionRow>
{
    public void Configure(EntityTypeBuilder<ActiveSearchVersionRow> builder)
    {
        builder.ToTable("processing_authority", "search", table =>
            table.HasCheckConstraint("processing_authority_singleton", "id = 1"));
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).ValueGeneratedNever();
    }
}

internal sealed class EfSearchProcessingAuthority(BandUpDbContext context, ISearchChunker chunker) : ISearchProcessingAuthority
{
    public async Task<ActiveSearchVersion?> ReadAsync(CancellationToken cancellationToken) =>
        (await context.Set<ActiveSearchVersionRow>().AsNoTracking().SingleOrDefaultAsync(cancellationToken))?.Identity();

    public async Task<ActiveSearchVersion?> TryActivateAsync(Guid? expectedGeneration, CancellationToken cancellationToken)
    {
        var version = chunker.Version;
        var generation = Guid.CreateVersion7();
        int changed = expectedGeneration is null
            ? await context.Database.ExecuteSqlAsync($"""
                INSERT INTO search.processing_authority (id, generation, model, model_revision, encoder_version, chunker_version)
                VALUES (1, {generation}, {version.Model}, {version.ModelRevision}, {version.EncoderVersion}, {version.ChunkerVersion})
                ON CONFLICT (id) DO NOTHING
                """, cancellationToken)
            : await context.Database.ExecuteSqlAsync($"""
                UPDATE search.processing_authority
                SET generation = {generation}, model = {version.Model}, model_revision = {version.ModelRevision},
                    encoder_version = {version.EncoderVersion}, chunker_version = {version.ChunkerVersion}
                WHERE id = 1 AND generation = {expectedGeneration.Value}
                """, cancellationToken);
        return changed == 1 ? new(generation, version) : null;
    }

    /// <summary>Holds the authority row until the index transaction commits or rolls back. Activation takes its write lock.</summary>
    internal static async Task<bool> IsActiveAndLockAsync(BandUpDbContext context, ActiveSearchVersion expected, CancellationToken ct)
    {
        var rows = await context.Set<ActiveSearchVersionRow>().FromSql(
            $"SELECT * FROM search.processing_authority WHERE id = 1 FOR SHARE").AsNoTracking().ToListAsync(ct);
        return rows.SingleOrDefault()?.Identity() == expected;
    }
}
