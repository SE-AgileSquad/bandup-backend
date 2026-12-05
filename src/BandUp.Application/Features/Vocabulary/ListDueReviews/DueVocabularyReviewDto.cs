using System.Text.Json.Serialization;

namespace BandUp.Application.Features.Vocabulary.ListDueReviews;

public sealed record DueVocabularyReviewDto(
    Guid Id,
    Guid VocabCardId,
    string Word,
    string ContextSentence,
    DateOnly DueDate,
    int LeitnerBox,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Paraphrase = null)
{
    public Guid? VocabularyId { get; init; }
}
