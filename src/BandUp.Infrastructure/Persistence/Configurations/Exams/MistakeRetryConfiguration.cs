using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Exams;

internal sealed class MistakeRetryConfiguration : IEntityTypeConfiguration<MistakeRetry>
{
    public void Configure(EntityTypeBuilder<MistakeRetry> builder)
    {
        builder.ToTable("mistake_retries", AttemptConfiguration.Schema);
        builder.HasKey(retry => retry.Id);
        builder.Property(retry => retry.Id).ValueGeneratedNever();
        builder.Property(retry => retry.SelectedAnswer).HasMaxLength(Attempt.MaxAnswerLength).IsRequired();
        builder.Property(retry => retry.IdempotencyKey).HasMaxLength(MistakeRetry.MaxIdempotencyKeyLength).IsRequired();
        builder.Property(retry => retry.RetriedAt).HasColumnType("timestamptz");

        builder.HasOne<Attempt>().WithMany().HasForeignKey(retry => retry.AttemptId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Question>().WithMany().HasForeignKey(retry => retry.QuestionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(retry => new { retry.AttemptId, retry.QuestionId, retry.IdempotencyKey })
            .IsUnique().HasDatabaseName("ux_mistake_retries_occurrence_key");
        builder.HasIndex(retry => new { retry.AttemptId, retry.QuestionId, retry.RetriedAt, retry.Id })
            .IsDescending(false, false, true, true).HasDatabaseName("ix_mistake_retries_occurrence_latest");
        builder.HasIndex(retry => retry.QuestionId).HasDatabaseName("ix_mistake_retries_question_id");
    }
}
