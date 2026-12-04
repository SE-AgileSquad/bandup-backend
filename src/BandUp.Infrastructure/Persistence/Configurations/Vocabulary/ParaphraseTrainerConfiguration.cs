using BandUp.Domain.Exams;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Vocabulary;

internal sealed class ParaphraseTrainerSessionConfiguration : IEntityTypeConfiguration<ParaphraseTrainerSession>
{
    public void Configure(EntityTypeBuilder<ParaphraseTrainerSession> builder)
    {
        builder.ToTable("paraphrase_trainer_sessions", ParaphrasePairConfiguration.Schema, table =>
        {
            table.HasCheckConstraint("ck_trainer_sessions_attempt", "(mode = 'ReadingMistakes') = (attempt_id IS NOT NULL)");
            table.HasCheckConstraint("ck_trainer_sessions_lesson", "(mode = 'LessonPractice') = (lesson_id IS NOT NULL)");
            table.HasCheckConstraint("ck_trainer_sessions_expiry", "expires_at > created_at");
        });
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.Mode).HasConversion<string>();
        builder.HasEnumCheckConstraint<ParaphraseTrainerSession, ParaphraseTrainerMode>(nameof(ParaphraseTrainerSession.Mode));
        builder.Property(session => session.TimeZone).HasMaxLength(100).IsRequired();
        builder.Property(session => session.CreatedAt).HasColumnType("timestamptz");
        builder.Property(session => session.ExpiresAt).HasColumnType("timestamptz");
        builder.HasOne<User>().WithMany().HasForeignKey(session => session.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Attempt>().WithMany().HasForeignKey(session => session.AttemptId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Lesson>().WithMany().HasForeignKey(session => session.LessonId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(session => session.Exercises).WithOne().HasForeignKey(exercise => exercise.SessionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(session => session.Exercises).HasField("_exercises").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ParaphraseTrainerExerciseConfiguration : IEntityTypeConfiguration<ParaphraseTrainerExercise>
{
    public void Configure(EntityTypeBuilder<ParaphraseTrainerExercise> builder)
    {
        builder.ToTable("paraphrase_trainer_exercises", ParaphrasePairConfiguration.Schema, table =>
        {
            table.HasCheckConstraint("ck_trainer_exercises_position", "position BETWEEN 1 AND 5");
            table.HasCheckConstraint("ck_trainer_exercises_options", """
                correct_option_id <> first_distractor_id AND correct_option_id <> second_distractor_id
                AND first_distractor_id <> second_distractor_id
                """);
            table.HasCheckConstraint("ck_trainer_exercises_opportunity", "NOT initial_review OR expected_due_date IS NULL");
            table.HasCheckConstraint("ck_trainer_exercises_answer", """
                (answered_at IS NULL AND selected_option_id IS NULL AND idempotency_key IS NULL)
                OR (answered_at IS NOT NULL AND idempotency_key IS NOT NULL AND selected_option_id IS NOT NULL
                    AND selected_option_id IN (correct_option_id, first_distractor_id, second_distractor_id))
                """);
            table.HasCheckConstraint("ck_trainer_exercises_schedule", """
                (next_due_date IS NULL AND leitner_box_after IS NULL AND streak_correct_after IS NULL)
                OR (answered_at IS NOT NULL AND next_due_date IS NOT NULL AND leitner_box_after IS NOT NULL
                    AND streak_correct_after IS NOT NULL AND leitner_box_after BETWEEN 1 AND 5
                    AND streak_correct_after >= 0)
                """);
        });
        builder.HasKey(exercise => exercise.Id);
        builder.Property(exercise => exercise.Id).ValueGeneratedNever();
        builder.Property(exercise => exercise.IdempotencyKey).HasMaxLength(ParaphraseTrainerExercise.MaxIdempotencyKeyLength);
        builder.Property(exercise => exercise.AnsweredAt).HasColumnType("timestamptz");
        builder.Property(exercise => exercise.ExpectedDueDate).HasColumnType("date");
        builder.Property(exercise => exercise.NextDueDate).HasColumnType("date");
        builder.HasIndex(exercise => new { exercise.SessionId, exercise.Position }).IsUnique();
        builder.HasIndex(exercise => new { exercise.SessionId, exercise.ParaphrasePairId }).IsUnique();
        builder.HasIndex(exercise => new { exercise.SessionId, exercise.IdempotencyKey }).IsUnique()
            .HasFilter("idempotency_key IS NOT NULL");
        builder.HasOne<ParaphrasePair>().WithMany().HasForeignKey(exercise => exercise.ParaphrasePairId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
