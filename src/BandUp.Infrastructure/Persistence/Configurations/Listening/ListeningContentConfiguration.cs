using BandUp.Domain.Identity;
using BandUp.Domain.Listening;
using BandUp.Domain.Media;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
namespace BandUp.Infrastructure.Persistence.Configurations.Listening;

internal sealed class ListeningRecordingConfiguration : IEntityTypeConfiguration<ListeningRecording>
{
    public void Configure(EntityTypeBuilder<ListeningRecording> b)
    {
        b.ToTable("recordings", "listening", t =>
        {
            t.HasCheckConstraint("listening_recordings_status_check", "status IN ('Draft', 'Published', 'Archived')");
            t.HasCheckConstraint("listening_recordings_part_check", "part BETWEEN 1 AND 4 AND version > 0");
            t.HasCheckConstraint("listening_recordings_publication_check", "status = 'Draft' OR (published_at IS NOT NULL AND audio_asset_id IS NOT NULL AND final_review_confirmed)");
        });
        b.HasKey(r => r.Id); b.Property(r => r.Id).ValueGeneratedNever();
        b.HasAlternateKey(r => new { r.Id, r.RecordingId }).HasName("ak_listening_recording_version_identity");
        b.Property(r => r.Title).HasMaxLength(200); b.Property(r => r.SourceNote).HasMaxLength(2000); b.Property(r => r.UsageBasis).HasMaxLength(2000);
        b.HasIndex(r => new { r.RecordingId, r.Version }).IsUnique();
        b.HasIndex(r => r.RecordingId).IsUnique().HasFilter("status = 'Published'").HasDatabaseName("ux_listening_recordings_published");
        b.HasIndex(r => new { r.Status, r.UpdatedAt });
        b.HasOne<User>().WithMany().HasForeignKey(r => r.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<MediaImage>().WithMany().HasForeignKey(r => r.CoverImageId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ListeningAudioAsset>().WithMany().HasForeignKey(r => r.AudioAssetId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(r => r.Questions).WithOne().HasForeignKey(q => q.RecordingVersionId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(r => r.Transcript).WithOne().HasForeignKey(s => s.RecordingVersionId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class ListeningQuestionConfiguration : IEntityTypeConfiguration<ListeningContentQuestion>
{
    public void Configure(EntityTypeBuilder<ListeningContentQuestion> b)
    {
        b.ToTable("questions", "listening", t => t.HasCheckConstraint("listening_question_number_check", "number BETWEEN 1 AND 10"));
        b.HasKey(q => q.Id); b.Property(q => q.Id).ValueGeneratedNever();
        b.HasAlternateKey(q => new { q.RecordingVersionId, q.Id });
        b.HasIndex(q => new { q.RecordingVersionId, q.Number }).IsUnique();
        b.Property(q => q.DefinitionJson).HasColumnType("jsonb");
    }
}
internal sealed class ListeningSegmentConfiguration : IEntityTypeConfiguration<ListeningContentSegment>
{
    public void Configure(EntityTypeBuilder<ListeningContentSegment> b)
    {
        b.ToTable("transcript_segments", "listening", t => t.HasCheckConstraint("listening_segment_range_check", "\"order\" > 0 AND start_ms >= 0 AND end_ms > start_ms AND end_ms <= 900000 AND length(btrim(text)) > 0"));
        b.HasKey(s => s.Id); b.Property(s => s.Id).ValueGeneratedNever(); b.HasIndex(s => new { s.RecordingVersionId, s.Order });
    }
}
internal sealed class ListeningAudioConfiguration : IEntityTypeConfiguration<ListeningAudioAsset>
{
    public void Configure(EntityTypeBuilder<ListeningAudioAsset> b)
    {
        b.ToTable("audio_assets", "listening", t =>
        {
            t.HasCheckConstraint("listening_audio_status_check", "status IN ('Processing', 'Ready', 'Failed')");
            t.HasCheckConstraint("listening_audio_ready_check", "status <> 'Ready' OR (duration_ms BETWEEN 1 AND 900000 AND size_bytes BETWEEN 1 AND 30000000 AND format IN ('mp3', 'm4a'))");
        });
        b.HasKey(a => a.Id); b.Property(a => a.Id).ValueGeneratedNever(); b.HasIndex(a => a.StorageKey).IsUnique();
        b.HasIndex(a => new { a.Status, a.CreatedAt });
        b.HasOne<User>().WithMany().HasForeignKey(a => a.UploadedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
