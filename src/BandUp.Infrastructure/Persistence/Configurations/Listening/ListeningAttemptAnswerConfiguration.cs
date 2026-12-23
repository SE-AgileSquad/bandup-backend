using BandUp.Domain.Listening;
using BandUp.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Listening;

internal sealed class ListeningAttemptAnswerConfiguration : IEntityTypeConfiguration<ListeningAttemptAnswer>
{
    public void Configure(EntityTypeBuilder<ListeningAttemptAnswer> builder)
    {
        builder.ToTable("attempt_answers", ListeningAttemptConfiguration.Schema);
        builder.HasKey(answer => answer.Id).HasName("pk_listening_attempt_answers");
        builder.Property(answer => answer.Id).ValueGeneratedNever();
        builder.Property(answer => answer.Text).HasMaxLength(ListeningAttempt.MaxAnswerLength);
        builder.Property(answer => answer.Outcome).HasConversion<string>();
        builder.HasEnumCheckConstraint<ListeningAttemptAnswer, ListeningAnswerOutcome>(nameof(ListeningAttemptAnswer.Outcome), "listening_attempt_answers_outcome_check");

        builder.HasIndex(answer => new { answer.AttemptId, answer.AnswerSlotId })
            .IsUnique().HasDatabaseName("ux_listening_attempt_answers_attempt_slot");
        builder.HasIndex(answer => new { answer.AttemptId, answer.RecordingVersionId })
            .HasDatabaseName("ix_listening_attempt_answers_attempt_version");

        builder.ToTable(table =>
        {
            table.HasCheckConstraint("listening_attempt_answers_slot_check", "answer_slot_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("listening_attempt_answers_option_check", "selected_option_id IS NULL OR selected_option_id <> '00000000-0000-0000-0000-000000000000'::uuid");
            table.HasCheckConstraint("listening_attempt_answers_shape_check", """
                (((selected_option_id IS NOT NULL AND text IS NULL)
                    OR (selected_option_id IS NULL AND text IS NOT NULL AND length(btrim(text)) > 0))
                    AND (outcome IS NULL OR outcome IN ('Correct', 'Incorrect')))
                OR (selected_option_id IS NULL AND text IS NULL AND outcome IS NOT NULL AND outcome = 'Unanswered')
                """);
        });

        builder.HasOne<ListeningContentQuestion>().WithMany().HasForeignKey(a => new { a.RecordingVersionId, a.AnswerSlotId })
            .HasPrincipalKey(q => new { q.RecordingVersionId, q.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
