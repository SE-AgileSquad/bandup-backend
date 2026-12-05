using BandUp.Domain.Content;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Content;

internal sealed class QuestionVocabularyConfiguration : IEntityTypeConfiguration<QuestionVocabulary>
{
    public void Configure(EntityTypeBuilder<QuestionVocabulary> builder)
    {
        builder.ToTable("question_vocabulary", PassageConfiguration.Schema);
        builder.HasKey(link => new { link.QuestionId, link.VocabularyId });
        builder.HasOne<VocabularyWord>().WithMany().HasForeignKey(link => link.VocabularyId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(link => link.VocabularyId);
    }
}
