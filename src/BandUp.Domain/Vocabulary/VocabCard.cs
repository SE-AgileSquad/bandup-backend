using BandUp.Domain.Common;

namespace BandUp.Domain.Vocabulary;

public sealed class VocabCard : Entity
{
    public const int MaxMeaningLength = 500;
    private VocabCard()
    {
    }

    public Guid UserId { get; private set; }
    public Guid? SourceQuestionId { get; private set; }
    public string Word { get; private set; } = null!;
    public string ContextSentence { get; private set; } = null!;
    public string? Meaning { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static VocabCard Create(
        Guid userId,
        string word,
        string contextSentence,
        DateTimeOffset createdAt,
        Guid? sourceQuestionId = null,
        string? meaning = null)
    {
        if (userId == Guid.Empty || sourceQuestionId == Guid.Empty)
        {
            throw new DomainException("A vocabulary card requires an owner and a valid question ID when linked.");
        }

        if (string.IsNullOrWhiteSpace(word) || string.IsNullOrWhiteSpace(contextSentence))
        {
            throw new DomainException("A vocabulary card requires a word and a context sentence.");
        }
        if (meaning is { Length: > MaxMeaningLength })
        {
            throw new DomainException("The vocabulary meaning is too long.");
        }

        return new VocabCard
        {
            UserId = userId,
            SourceQuestionId = sourceQuestionId,
            Word = word.Trim(),
            ContextSentence = contextSentence,
            Meaning = string.IsNullOrWhiteSpace(meaning) ? null : meaning.Trim(),
            CreatedAt = createdAt,
        };
    }
}
