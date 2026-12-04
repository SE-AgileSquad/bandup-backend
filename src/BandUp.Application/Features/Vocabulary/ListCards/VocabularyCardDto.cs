namespace BandUp.Application.Features.Vocabulary.ListCards;

public sealed record VocabularyCardDto(
    Guid CardId,
    Guid ReviewId,
    string Word,
    string ContextSentence,
    string? Paraphrase,
    DateTimeOffset CreatedAt,
    DateOnly DueDate,
    int LeitnerBox,
    int StreakCorrect);
