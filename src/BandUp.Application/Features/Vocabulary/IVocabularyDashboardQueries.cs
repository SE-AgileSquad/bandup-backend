using System.Text.Json.Serialization;

namespace BandUp.Application.Features.Vocabulary;

/// <summary>Owner-scoped review statistics from the Vocabulary module.</summary>
public interface IVocabularyDashboardQueries
{
    bool HasReviewHistory { get; }

    Task<int> CountDueParaphrasesAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Count committed SRS completions in [weekStartUtc, cutoffUtc], including both outcomes.
    /// Read both queues' due counts, weekly history and the vocabulary preview from one snapshot.
    /// Return at most previewLimit vocabulary items ordered by due date and then review ID.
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
    IReadOnlyList<VocabularyDashboardReviewItemDto> PreviewItems)
{
    public int DueVocabularyCount => DueCount;
    public int DueParaphraseCount { get; init; }
    public int TotalDueCount => DueVocabularyCount + DueParaphraseCount;
}

public sealed record VocabularyDashboardReviewItemDto(
    Guid ReviewId,
    string Word,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Paraphrase,
    DateOnly DueDate);
