using BandUp.Application.Common;
using BandUp.Domain.Content;

namespace BandUp.Application.Features.Reading;

/// <summary>
/// Learner-facing reads of Reading content. Nothing here projects an answer key.
/// </summary>
public interface IReadingQueries
{
    Task<PassageSummaryDto?> FindRecommendedPassageAsync(DateTimeOffset now, CancellationToken cancellationToken);

    Task<PagedResult<PassageSummaryDto>> ListPublishedPassagesAsync(
        PageRequest page,
        CancellationToken cancellationToken);

    /// <summary>
    /// The published passage with its published questions, or null when it does not exist or is
    /// not published. Questions come back without <see cref="QuestionDto.RelatedLessonId"/>.
    /// </summary>
    Task<PassageDto?> GetPublishedPassageAsync(Guid passageId, CancellationToken cancellationToken);

    // Callers must establish attempt ownership before reading a possibly archived version.
    Task<PassageDto?> GetAttemptPassageAsync(Guid passageId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ReadingAnswerSlot>> GetAttemptAnswerSlotsAsync(Guid passageId, CancellationToken cancellationToken);
}

public sealed record ReadingAnswerSlot(Guid Id, QuestionType Type, IReadOnlyList<QuestionOption>? Options, Guid? HeadingGroupId);
