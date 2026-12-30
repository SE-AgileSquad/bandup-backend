using System.Text.Json.Serialization;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Reading;

/// <summary>
/// A question as a learner may see it. It deliberately has no answer, explanation, evidence
/// sentence, misleading sentence or unspecified part: those are revealed only by the result of
/// a submitted attempt. <see cref="RelatedLessonId"/> is the lesson mapped to the question type.
/// </summary>
public sealed record QuestionDto(
    Guid Id,
    QuestionType Type,
    string Prompt,
    int SortOrder,
    Guid? RelatedLessonId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<QuestionOption>? Options { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnswerWordLimit? WordLimit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? HeadingGroupId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ParagraphId { get; init; }
}
