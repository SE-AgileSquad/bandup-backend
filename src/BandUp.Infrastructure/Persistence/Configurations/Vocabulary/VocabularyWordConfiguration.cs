using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Vocabulary;

internal sealed class VocabularyWordConfiguration : IEntityTypeConfiguration<VocabularyWord>
{
    public void Configure(EntityTypeBuilder<VocabularyWord> builder)
    {
        builder.ToTable("words", ParaphrasePairConfiguration.Schema, table =>
        {
            table.HasCheckConstraint("words_word_not_blank", "length(btrim(word::text)) > 0");
            table.HasCheckConstraint("words_paraphrase_not_blank", "length(btrim(paraphrase)) > 0");
            table.HasCheckConstraint("words_context_not_blank", "length(btrim(context_sentence)) > 0");
        });
        builder.HasKey(word => word.Id);
        builder.Property(word => word.Id).ValueGeneratedNever();
        builder.Property(word => word.Word).HasColumnType("citext").IsRequired();
        builder.Property(word => word.Paraphrase).IsRequired();
        builder.Property(word => word.ContextSentence).IsRequired();
        builder.HasIndex(word => word.Word).IsUnique();
    }
}
