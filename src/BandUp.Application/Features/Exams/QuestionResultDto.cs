using System.Text.Json.Serialization;
using BandUp.Application.Features.Learning;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams;

/// <summary>
/// One question of a submitted attempt, with the answer key revealed. <see cref="RelatedLessonId"/>
/// is set only for a question answered wrongly or not at all. <see cref="ParaphrasePairs"/> are the
/// approved pairs for the question (empty when it has none), so the review can show how the
/// question's wording maps onto the passage.
/// </summary>
public sealed record QuestionResultDto(
    Guid QuestionId,
    QuestionType Type,
    string Prompt,
    int SortOrder,
    string? SelectedAnswer,
    bool IsCorrect,
    string CorrectAnswer,
    string? Explanation,
    string? EvidenceSentence,
    string? UnspecifiedPart,
    Guid? RelatedLessonId,
    IReadOnlyList<ParaphrasePairDto> ParaphrasePairs)
{
    public IReadOnlyList<BandUp.Application.Features.Vocabulary.CatalogVocabularyDto> Vocabulary { get; init; } = [];
    public ReadingErrorPattern? ErrorPattern { get; init; }

    public string? MisleadingSentence { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<QuestionOption>? Options { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CorrectOptionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnswerWordLimit? WordLimit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? HeadingGroupId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ParagraphId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LessonRecommendationDto? Recommendation { get; init; }
}
