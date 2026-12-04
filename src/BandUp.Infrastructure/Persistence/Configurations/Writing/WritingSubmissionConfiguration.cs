using BandUp.Domain.Identity;
using BandUp.Domain.Writing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Writing;

internal sealed class WritingSubmissionConfiguration : IEntityTypeConfiguration<WritingSubmission>
{
    public void Configure(EntityTypeBuilder<WritingSubmission> builder)
    {
        builder.ToTable("writing_submissions", "writing", table =>
        {
            table.HasCheckConstraint("writing_submission_deadline", "queue_deadline > submitted_at");
            table.HasCheckConstraint("writing_submission_publish_attempts", "publish_attempts >= 0");
            table.HasCheckConstraint("writing_submission_lease", "(publish_lease_id IS NULL) = (publish_lease_expires_at IS NULL)");
            table.HasCheckConstraint("writing_submission_lifecycle", """
                (started_at IS NULL OR (started_at >= submitted_at AND started_at < queue_deadline))
                AND (completed_at IS NULL OR completed_at >= COALESCE(started_at, submitted_at))
                AND ((status = 'Queued' AND started_at IS NULL AND completed_at IS NULL)
                  OR (status = 'Processing' AND started_at IS NOT NULL AND completed_at IS NULL)
                  OR (status = 'Succeeded' AND started_at IS NOT NULL AND completed_at IS NOT NULL)
                  OR (status = 'Failed' AND completed_at IS NOT NULL AND (started_at IS NOT NULL OR completed_at >= queue_deadline)))
                """);
            table.HasCheckConstraint("writing_submission_processing_budget", """
                (processing_attempts = 0 AND processing_deadline IS NULL)
                OR (processing_attempts > 0 AND started_at IS NOT NULL
                    AND processing_deadline IS NOT NULL AND processing_deadline > started_at)
                """);
            table.HasCheckConstraint("writing_submission_processing_ownership", """
                (processing_lease_id IS NULL) = (processing_lease_expires_at IS NULL)
                AND (
                    (processing_lease_id IS NULL AND next_processing_attempt_at IS NULL
                        AND (status <> 'Processing' OR processing_deadline IS NULL))
                    OR (status = 'Processing' AND processing_deadline IS NOT NULL AND (
                        (processing_lease_id IS NOT NULL
                            AND processing_lease_id <> '00000000-0000-0000-0000-000000000000'
                            AND processing_lease_expires_at > started_at
                            AND processing_lease_expires_at <= processing_deadline
                            AND next_processing_attempt_at IS NULL)
                        OR (processing_lease_id IS NULL AND next_processing_attempt_at IS NOT NULL
                            AND next_processing_attempt_at > started_at
                            AND next_processing_attempt_at < processing_deadline)
                    ))
                )
                """);
        });
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Status).HasConversion<string>();
        builder.Property(s => s.ProcessingAttempts).HasDefaultValue(0);
        builder.Ignore(s => s.PromptSnapshot);
        builder.Property<string>("PromptTitle").IsRequired();
        builder.Property<string>("PromptText").IsRequired();
        builder.HasOne<User>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WritingPrompt>().WithMany().HasForeignKey(s => s.PromptId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(s => new { s.UserId, s.IdempotencyKey }).IsUnique();
        builder.HasIndex(s => new { s.UserId, s.SubmittedAt, s.Id }).IsDescending(false, true, true);
        builder.HasIndex(s => new { s.ProcessingLeaseExpiresAt, s.Id })
            .HasFilter("status = 'Processing' AND processing_lease_expires_at IS NOT NULL");
        builder.HasIndex(s => new { s.NextProcessingAttemptAt, s.Id })
            .HasFilter("status = 'Processing' AND next_processing_attempt_at IS NOT NULL");
    }
}
