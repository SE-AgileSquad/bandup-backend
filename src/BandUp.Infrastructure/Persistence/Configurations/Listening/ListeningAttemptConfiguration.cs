using BandUp.Domain.Identity;
using BandUp.Domain.Listening;
using BandUp.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Listening;

internal sealed class ListeningAttemptConfiguration : IEntityTypeConfiguration<ListeningAttempt>
{
    internal const string Schema = "listening";

    public void Configure(EntityTypeBuilder<ListeningAttempt> builder)
    {
        builder.ToTable("attempts", Schema);
        builder.HasKey(attempt => attempt.Id).HasName("pk_listening_attempts");
        builder.Property(attempt => attempt.Id).ValueGeneratedNever();
        builder.HasAlternateKey(attempt => new { attempt.Id, attempt.RecordingVersionId })
            .HasName("ak_listening_attempts_id_recording_version_id");

        builder.Property(attempt => attempt.Title).IsRequired();
        builder.Property(attempt => attempt.Status).HasConversion<string>();
        builder.HasEnumCheckConstraint<ListeningAttempt, ListeningAttemptStatus>(nameof(ListeningAttempt.Status), "listening_attempts_status_check");
        builder.Property(attempt => attempt.SubmissionReason).HasConversion<string>();
        builder.HasEnumCheckConstraint<ListeningAttempt, ListeningSubmissionReason>(nameof(ListeningAttempt.SubmissionReason), "listening_attempts_submission_reason_check");

        builder.Property(attempt => attempt.PreparedAt).HasColumnType("timestamptz");
        builder.Property(attempt => attempt.StartedAt).HasColumnType("timestamptz");
        builder.Property(attempt => attempt.DeadlineAt).HasColumnType("timestamptz");
        builder.Property(attempt => attempt.SubmittedAt).HasColumnType("timestamptz");

        builder.ToTable(table =>
        {
            table.HasCheckConstraint("listening_attempts_part_check", "part BETWEEN 1 AND 4");
            table.HasCheckConstraint("listening_attempts_duration_check", $"duration_ms BETWEEN 1 AND {ListeningAttempt.MaxAudioDurationMs}");
            table.HasCheckConstraint("listening_attempts_title_check", "length(btrim(title)) > 0");
            table.HasCheckConstraint("listening_attempts_count_check", "correct_count >= 0 AND incorrect_count >= 0 AND unanswered_count >= 0");
            table.HasCheckConstraint("listening_attempts_type_counts_check", $"""
                (single_choice_question_count IS NULL AND single_choice_correct_count IS NULL)
                OR (status = 'Submitted' AND single_choice_question_count IS NOT NULL AND single_choice_correct_count IS NOT NULL
                    AND single_choice_question_count BETWEEN 0 AND {ListeningAttempt.QuestionsPerPart}
                    AND single_choice_correct_count BETWEEN 0 AND single_choice_question_count
                    AND (correct_count - single_choice_correct_count) BETWEEN 0 AND ({ListeningAttempt.QuestionsPerPart} - single_choice_question_count))
                """);
            table.HasCheckConstraint("listening_attempts_lifecycle_check", $"""
                (status = 'Ready' AND started_at IS NULL AND deadline_at IS NULL
                    AND submitted_at IS NULL AND submission_reason IS NULL
                    AND correct_count = 0 AND incorrect_count = 0 AND unanswered_count = 0)
                OR (status IN ('InProgress', 'Submitted') AND started_at IS NOT NULL AND deadline_at IS NOT NULL
                    AND started_at >= prepared_at AND deadline_at >= started_at + duration_ms * interval '1 millisecond'
                    AND ((status = 'InProgress' AND submitted_at IS NULL AND submission_reason IS NULL
                            AND correct_count = 0 AND incorrect_count = 0 AND unanswered_count = 0)
                        OR (status = 'Submitted' AND submitted_at IS NOT NULL AND submission_reason IS NOT NULL
                            AND submitted_at >= started_at AND correct_count + incorrect_count + unanswered_count = {ListeningAttempt.QuestionsPerPart}
                            AND ((submission_reason = 'Manual' AND submitted_at < deadline_at)
                                OR (submission_reason = 'Deadline' AND submitted_at >= deadline_at)))))
                """);
        });

        builder.HasIndex(attempt => new { attempt.UserId, attempt.RecordingVersionId })
            .IsUnique().HasFilter("status IN ('Ready', 'InProgress')")
            .HasDatabaseName("ux_listening_attempts_user_version_open");
        builder.HasIndex(attempt => new { attempt.UserId, attempt.PreparedAt, attempt.Id })
            .IsDescending(false, true, true)
            .HasDatabaseName("ix_listening_attempts_user_prepared");
        builder.HasIndex(attempt => new { attempt.UserId, attempt.RecordingVersionId, attempt.PreparedAt, attempt.Id })
            .IsDescending(false, false, true, true)
            .HasDatabaseName("ix_listening_attempts_user_version_prepared");

        builder.HasOne<User>().WithMany().HasForeignKey(attempt => attempt.UserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_listening_attempts_users_user_id");

        builder.HasOne<ListeningRecording>().WithMany().HasForeignKey(a => new { a.RecordingVersionId, a.RecordingId })
            .HasPrincipalKey(r => new { r.Id, r.RecordingId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ListeningAudioAsset>().WithMany().HasForeignKey(a => a.AudioAssetId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(attempt => attempt.Answers).WithOne()
            .HasForeignKey(answer => new { answer.AttemptId, answer.RecordingVersionId })
            .HasPrincipalKey(attempt => new { attempt.Id, attempt.RecordingVersionId })
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_listening_attempt_answers_attempt_version");
        builder.Navigation(attempt => attempt.Answers).HasField("_answers").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
