using System.Text.Json.Serialization;

namespace BandUp.Application.Features.Vocabulary;

/// <summary>Owner-scoped review statistics from the Vocabulary module.</summary>
public interface IVocabularyDashboardQueries
{
    /// <summary>
    /// Count vocabulary completions in [weekStartUtc, cutoffUtc], including both outcomes.
    /// Use the same due rules as the Vocabulary queue and activity read, including overdue cards.
    /// Read the due count and preview from the same snapshot. Return at most previewLimit items
    /// ordered by due date and then review ID.
    /// </summary>
    Task<VocabularyDashboardReviewsDto> GetReviewsAsync(
        Guid userId,
        DateOnly localToday,
        DateTimeOffset weekStartUtc,
        DateTimeOffset cutoffUtc,
        int previewLimit,
        CancellationToken cancellationToken);
}

public sealed record VocabularyDashboardReviewsDto(
    int DueCount,
    int ReviewedThisWeek,
    IReadOnlyList<VocabularyDashboardReviewItemDto> PreviewItems);

public sealed record VocabularyDashboardReviewItemDto(
    Guid ReviewId,
    string Word,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Paraphrase,
    DateOnly DueDate);
