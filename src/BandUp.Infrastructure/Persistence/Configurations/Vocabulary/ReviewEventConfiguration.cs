using BandUp.Domain.Identity;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BandUp.Infrastructure.Persistence.Configurations.Vocabulary;

internal sealed class ReviewEventConfiguration : IEntityTypeConfiguration<ReviewEvent>
{
    public void Configure(EntityTypeBuilder<ReviewEvent> builder)
    {
        builder.ToTable("review_events", ParaphrasePairConfiguration.Schema, table =>
        {
            table.HasCheckConstraint("review_events_box_check", "leitner_box BETWEEN 1 AND 5");
            table.HasCheckConstraint("review_events_streak_check", "streak_correct >= 0");
            table.HasCheckConstraint("review_events_active_review_check", "active_review_item_id = review_item_id");
        });
        builder.Property(completion => completion.ItemType).HasConversion<string>();
        builder.HasKey(completion => completion.Id);
        builder.Property(completion => completion.Id).ValueGeneratedNever();
        builder.Property(completion => completion.IdempotencyKey).HasMaxLength(100);
        builder.Property(completion => completion.TimeZoneId).HasMaxLength(100).IsRequired();
        builder.HasIndex(completion => new { completion.UserId, completion.ReviewedAtUtc });
        builder.HasIndex(completion => new { completion.UserId, completion.ReviewItemId });
        builder.HasIndex(completion => new { completion.UserId, completion.IdempotencyKey })
            .IsUnique().HasFilter("idempotency_key IS NOT NULL");
        builder.HasOne<User>().WithMany().HasForeignKey(completion => completion.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ReviewItem>().WithMany()
            .HasForeignKey(completion => new { completion.UserId, completion.ActiveReviewItemId })
            .HasPrincipalKey(review => new { review.UserId, review.Id }).OnDelete(DeleteBehavior.SetNull);
    }
}
