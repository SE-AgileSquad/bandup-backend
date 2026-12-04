using BandUp.Domain.Common;

namespace BandUp.Domain.Vocabulary;

// Shared admin-authored content. Learner ownership and scheduling belong to review records.
public sealed class VocabularyWord : Entity
{
    private VocabularyWord() { }

    public string Word { get; private set; } = null!;
    public string Paraphrase { get; private set; } = null!;
    public string ContextSentence { get; private set; } = null!;
    public bool IsActive { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public static VocabularyWord Create(string word, string paraphrase, string contextSentence, DateTimeOffset now)
    {
        var entry = new VocabularyWord { CreatedAt = now };
        entry.Edit(word, paraphrase, contextSentence, now);
        return entry;
    }

    public void Edit(string word, string paraphrase, string contextSentence, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(word) || string.IsNullOrWhiteSpace(paraphrase)
            || string.IsNullOrWhiteSpace(contextSentence))
        {
            throw new DomainException("A vocabulary word requires a word, paraphrase and context sentence.");
        }
        word = word.Trim();
        paraphrase = paraphrase.Trim();
        contextSentence = contextSentence.Trim();
        if (Word == word && Paraphrase == paraphrase && ContextSentence == contextSentence)
        {
            return;
        }
        Word = word;
        Paraphrase = paraphrase;
        ContextSentence = contextSentence;
        UpdatedAt = now;
    }

    public void Deactivate(DateTimeOffset now)
    {
        if (IsActive)
        {
            IsActive = false;
            UpdatedAt = now;
        }
    }
}
