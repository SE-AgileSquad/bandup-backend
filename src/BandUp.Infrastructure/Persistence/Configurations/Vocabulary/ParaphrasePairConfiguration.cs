using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Vocabulary;

internal sealed class ParaphrasePairConfiguration : IEntityTypeConfiguration<ParaphrasePair>
{
    internal const string Schema = "vocabulary";

    public void Configure(EntityTypeBuilder<ParaphrasePair> builder)
    {
        builder.ToTable("paraphrase_pairs", Schema, table =>
        {
            table.HasCheckConstraint("ck_paraphrase_pairs_exercise_fields", """
                (distractor_one IS NULL AND distractor_two IS NULL AND exercise_explanation IS NULL AND lesson_id IS NULL)
                OR (distractor_one IS NOT NULL AND distractor_two IS NOT NULL AND exercise_explanation IS NOT NULL)
                """);
            table.HasCheckConstraint("ck_paraphrase_pairs_trainer_approval", """
                (trainer_approved_at IS NULL AND trainer_approved_by IS NULL)
                OR (trainer_approved_at IS NOT NULL AND trainer_approved_by IS NOT NULL
                    AND status = 'Approved' AND exercise_explanation IS NOT NULL)
                """);
            table.HasCheckConstraint("ck_paraphrase_pairs_trainer_withdrawal", """
                (trainer_withdrawn_at IS NULL AND trainer_withdrawn_by IS NULL)
                OR (trainer_withdrawn_at IS NOT NULL AND trainer_withdrawn_by IS NOT NULL
                    AND trainer_approved_at IS NOT NULL)
                """);
        });
        builder.HasKey(pair => pair.Id);
        builder.Property(pair => pair.Id).ValueGeneratedNever();

        builder.Property(pair => pair.SourceSentence).IsRequired();
        builder.Property(pair => pair.EquivalentSentence).IsRequired();
        builder.Property(pair => pair.Status).HasConversion<string>();
        builder.HasEnumCheckConstraint<ParaphrasePair, ParaphrasePairStatus>(nameof(ParaphrasePair.Status));
        builder.Property(pair => pair.DistractorOne).HasMaxLength(ParaphrasePair.MaxExerciseSentenceLength);
        builder.Property(pair => pair.DistractorTwo).HasMaxLength(ParaphrasePair.MaxExerciseSentenceLength);
        builder.Property(pair => pair.ExerciseExplanation).HasMaxLength(ParaphrasePair.MaxExerciseExplanationLength);
        builder.Property(pair => pair.TrainerApprovedAt).HasColumnType("timestamptz");
        builder.Property(pair => pair.TrainerWithdrawnAt).HasColumnType("timestamptz");

        builder.HasOne<Question>()
            .WithMany()
            .HasForeignKey(pair => pair.QuestionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(pair => pair.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Lesson>().WithMany().HasForeignKey(pair => pair.LessonId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(pair => pair.TrainerApprovedBy).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(pair => pair.TrainerWithdrawnBy).OnDelete(DeleteBehavior.Restrict);
    }
}
