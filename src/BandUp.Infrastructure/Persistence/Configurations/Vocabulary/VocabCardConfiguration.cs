using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Vocabulary;

internal sealed class VocabCardConfiguration : IEntityTypeConfiguration<VocabCard>
{
    public void Configure(EntityTypeBuilder<VocabCard> builder)
    {
        builder.ToTable("vocab_cards", ParaphrasePairConfiguration.Schema);
        builder.HasKey(card => card.Id);
        builder.Property(card => card.Id).ValueGeneratedNever();

        builder.Property(card => card.Word).HasColumnType("citext").IsRequired();
        builder.Property(card => card.ContextSentence).IsRequired();
        builder.Property(card => card.Meaning).HasMaxLength(VocabCard.MaxMeaningLength);
        builder.HasIndex(card => new { card.UserId, card.Word }).IsUnique().HasFilter("vocabulary_id IS NULL");
        builder.HasIndex(card => new { card.UserId, card.VocabularyId }).IsUnique().HasFilter("vocabulary_id IS NOT NULL");
        builder.HasOne(card => card.CatalogWord).WithMany().HasForeignKey(card => card.VocabularyId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(card => card.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Question>()
            .WithMany()
            .HasForeignKey(card => card.SourceQuestionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
