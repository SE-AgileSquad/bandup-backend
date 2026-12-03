using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Learning;

internal sealed class StudyActivityHeartbeatConfiguration : IEntityTypeConfiguration<StudyActivityHeartbeat>
{
    public void Configure(EntityTypeBuilder<StudyActivityHeartbeat> builder)
    {
        builder.ToTable("study_activity_heartbeats", LessonConfiguration.Schema, table =>
        {
            table.HasCheckConstraint("study_activity_sequence_check", "sequence > 0");
            table.HasCheckConstraint("study_activity_interval_check", "active_from IS NULL OR active_from < observed_at");
        });
        builder.HasKey(heartbeat => new { heartbeat.UserId, heartbeat.SessionId, heartbeat.Sequence });
        builder.Property(heartbeat => heartbeat.Area).HasConversion<string>();
        builder.HasEnumCheckConstraint<StudyActivityHeartbeat, StudyArea>(nameof(StudyActivityHeartbeat.Area));
        builder.HasIndex(heartbeat => new { heartbeat.UserId, heartbeat.ObservedAt })
            .HasFilter("active_from IS NOT NULL");
        builder.HasOne<User>().WithMany().HasForeignKey(heartbeat => heartbeat.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
