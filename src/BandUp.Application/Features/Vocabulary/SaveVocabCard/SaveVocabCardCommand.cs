using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Vocabulary.SaveVocabCard;

public sealed record SaveVocabCardCommand(string? Word, string? ContextSentence, Guid? SourceQuestionId, string? TimeZone = null,
    string? Meaning = null, string? Paraphrase = null, Guid? SourceParaphrasePairId = null)
    : ICommand<SavedVocabCardDto>;
