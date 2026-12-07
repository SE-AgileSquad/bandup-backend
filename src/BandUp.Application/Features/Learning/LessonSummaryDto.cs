using BandUp.Application.Features.Media.Learner;
using System.Text.Json.Serialization;
using BandUp.Domain.Content;

namespace BandUp.Application.Features.Learning;

public sealed record LessonSummaryDto(Guid Id, string Title, QuestionType QuestionType, int SortOrder)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public ContentPhotoDto? Photo { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public DateTimeOffset? CompletedAt { get; init; }

    public bool IsCompleted => CompletedAt.HasValue;
}
