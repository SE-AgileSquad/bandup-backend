using System.Text.Json;
using BandUp.Domain.Content;
using BandUp.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Content;

internal sealed class QuestionConfiguration : IEntityTypeConfiguration<Question>
{
    public void Configure(EntityTypeBuilder<Question> builder)
    {
        builder.ToTable("questions", PassageConfiguration.Schema);
        builder.HasKey(question => question.Id);
        builder.Property(question => question.Id).ValueGeneratedNever();

        builder.HasMany(question => question.VocabularyLinks).WithOne()
            .HasForeignKey(link => link.QuestionId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(question => question.VocabularyLinks).HasField("_vocabularyLinks")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasOne<BandUp.Domain.Learning.Lesson>().WithMany().HasForeignKey(question => question.LessonId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(question => question.Prompt).IsRequired();
        builder.Property(question => question.Type).HasConversion<string>();
        builder.Property(question => question.Status).HasConversion<string>();
        builder.Property(question => question.Settings).HasColumnType("jsonb")
            .HasConversion(settings => JsonSerializer.Serialize(settings, JsonSerializerOptions.Web),
                json => JsonSerializer.Deserialize<ReadingQuestionSettings>(json, JsonSerializerOptions.Web));

        builder.HasEnumCheckConstraint<Question, QuestionType>(nameof(Question.Type));
        builder.HasEnumCheckConstraint<Question, QuestionStatus>(nameof(Question.Status));
    }
}
