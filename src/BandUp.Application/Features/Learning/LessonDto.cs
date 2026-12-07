using BandUp.Application.Features.Media.Learner;
using System.Text.Json.Serialization;
using BandUp.Domain.Content;

namespace BandUp.Application.Features.Learning;

public sealed record LessonDto(
    Guid Id,
    string Title,
    string Body,
    QuestionType QuestionType,
    int SortOrder,
    IReadOnlyList<LessonExampleDto> Examples,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? CompletedAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public ContentPhotoDto? Photo { get; init; }

    public bool HasPracticeExercises { get; init; }
    public bool IsCompleted => CompletedAt.HasValue;
}
