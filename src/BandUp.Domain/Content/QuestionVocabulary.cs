namespace BandUp.Domain.Content;

public sealed class QuestionVocabulary
{
    private QuestionVocabulary() { }

    internal QuestionVocabulary(Guid questionId, Guid vocabularyId)
    {
        QuestionId = questionId;
        VocabularyId = vocabularyId;
    }

    public Guid QuestionId { get; private set; }
    public Guid VocabularyId { get; private set; }
}
