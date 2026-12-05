namespace BandUp.Application.Features.Vocabulary.SaveVocabCard;

public sealed record SavedVocabCardDto(Guid Id, Guid ReviewId, DateOnly DueDate)
{
    public string? Meaning { get; init; }
    public Guid? VocabularyId { get; init; }
}
