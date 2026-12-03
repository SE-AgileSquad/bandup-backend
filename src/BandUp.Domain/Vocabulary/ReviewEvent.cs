using BandUp.Domain.Common;

namespace BandUp.Domain.Vocabulary;

/// <summary>One committed vocabulary completion and its immutable response snapshot.</summary>
public sealed class ReviewEvent : Entity
{
    private ReviewEvent() { }

    public Guid UserId { get; private set; }
    public Guid ReviewItemId { get; private set; }
    public bool IsCorrect { get; private set; }
    public DateTimeOffset ReviewedAtUtc { get; private set; }
    public string TimeZoneId { get; private set; } = null!;
    public string? IdempotencyKey { get; private set; }
    public int LeitnerBox { get; private set; }
    public DateOnly DueDate { get; private set; }
    public int StreakCorrect { get; private set; }

    public static ReviewEvent Create(ReviewItem review, bool isCorrect, string timeZoneId, string? idempotencyKey)
    {
        ArgumentNullException.ThrowIfNull(review);
        if (review.ItemType != ReviewItemType.Vocab || review.LastReviewedAt is not { } reviewedAt)
        {
            throw new DomainException("A vocabulary review must be completed before recording its event.");
        }
        if (string.IsNullOrWhiteSpace(timeZoneId) || timeZoneId.Length > 100
            || idempotencyKey is not null && (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100))
        {
            throw new DomainException("Invalid review request metadata.");
        }
        return new ReviewEvent
        {
            UserId = review.UserId, ReviewItemId = review.Id, IsCorrect = isCorrect,
            ReviewedAtUtc = reviewedAt.ToUniversalTime(), TimeZoneId = timeZoneId, IdempotencyKey = idempotencyKey,
            LeitnerBox = review.LeitnerBox, DueDate = review.DueDate, StreakCorrect = review.StreakCorrect,
        };
    }
}
