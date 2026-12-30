using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams;

/// <summary>
/// Answer keys for grading and reviewing submitted exams. Learner-facing attempt state
/// never uses these queries.
/// </summary>
public interface IAnswerKeyQueries
{
    /// <summary>
    /// A key for each published question of the passage that has an answer key.
    /// </summary>
    Task<IReadOnlyList<ScoringKey>> GetScoringKeysAsync(Guid passageId, CancellationToken cancellationToken);

    /// <summary>
    /// The same questions with the material shown after an exam: correct answer, explanation and
    /// evidence. Archived passages retain their published questions and original keys.
    /// </summary>
    Task<IReadOnlyList<QuestionReview>> GetReviewAsync(Guid passageId, CancellationToken cancellationToken);
}

public sealed record QuestionReview(
    Guid QuestionId,
    QuestionType Type,
    string Prompt,
    int SortOrder,
    string CorrectAnswer,
    string? Explanation,
    string? EvidenceSentence,
    string? UnspecifiedPart,
    string? MisleadingSentence)
{
    public ReadingQuestionSettings? Settings { get; init; }
}
