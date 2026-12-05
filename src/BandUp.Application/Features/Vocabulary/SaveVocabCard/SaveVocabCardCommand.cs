using BandUp.Application.Abstractions;
namespace BandUp.Application.Features.Vocabulary.SaveVocabCard;
public sealed record SaveVocabCardCommand(Guid VocabularyId, Guid? SourceQuestionId = null, string? TimeZone = null)
    : ICommand<SavedVocabCardDto>;
