using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Vocabulary.RecordVocabularyReview;

public sealed record RecordVocabularyReviewCommand(Guid ReviewId, bool? IsCorrect, string? TimeZone = null, string? IdempotencyKey = null)
    : ICommand<VocabularyReviewDto>;
