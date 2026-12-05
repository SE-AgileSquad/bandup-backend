using BandUp.Domain.Common;

namespace BandUp.Domain.Vocabulary;

public sealed class VocabCard : Entity
{
    public const int MaxMeaningLength = 500;
    private VocabCard()
    {
    }

    public Guid UserId { get; private set; }
    public Guid? VocabularyId { get; private set; }
    public VocabularyWord? CatalogWord { get; private set; }

    public static VocabCard Save(Guid userId, VocabularyWord word, DateTimeOffset now, Guid? sourceQuestionId = null)
    {
        if (!word.IsActive)
        {
            throw new DomainException("Only active catalog words can be saved.");
        }
        var card = Create(userId, word.Word, word.ContextSentence, now, sourceQuestionId, paraphrase: word.Paraphrase);
        card.VocabularyId = word.Id;
        return card;
    }

    public Guid? SourceQuestionId { get; private set; }
    public string Word { get; private set; } = null!;
    public string ContextSentence { get; private set; } = null!;
    public string? Meaning { get; private set; }
    public string? Paraphrase { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static VocabCard Create(
        Guid userId,
        string word,
        string contextSentence,
        DateTimeOffset createdAt,
        Guid? sourceQuestionId = null,
        string? meaning = null,
        string? paraphrase = null)
    {
        if (userId == Guid.Empty || sourceQuestionId == Guid.Empty)
        {
            throw new DomainException("A vocabulary card requires an owner and a valid question ID when linked.");
        }

        if (string.IsNullOrWhiteSpace(word) || string.IsNullOrWhiteSpace(contextSentence))
        {
            throw new DomainException("A vocabulary card requires a word and a context sentence.");
        }
        var card = new VocabCard
        {
            UserId = userId,
            SourceQuestionId = sourceQuestionId,
            Word = word.Trim(),
            ContextSentence = contextSentence,
            Paraphrase = string.IsNullOrWhiteSpace(paraphrase) ? null : paraphrase.Trim(),
            CreatedAt = createdAt,
        };
        card.TryFillMeaning(meaning);
        return card;
    }

    public void EnrichParaphrase(string? paraphrase)
    {
        if (string.IsNullOrWhiteSpace(Paraphrase) && !string.IsNullOrWhiteSpace(paraphrase))
        {
            Paraphrase = paraphrase.Trim();
        }
    }

    public bool TryFillMeaning(string? meaning)
    {
        if (meaning is { Length: > MaxMeaningLength })
        {
            throw new DomainException("The vocabulary meaning is too long.");
        }

        if (string.IsNullOrWhiteSpace(meaning))
        {
            return true;
        }

        string normalized = meaning.Trim();
        Meaning ??= normalized;
        return Meaning == normalized;
    }
}
