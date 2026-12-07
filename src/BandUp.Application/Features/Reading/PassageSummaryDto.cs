using System.Text.Json.Serialization;
using BandUp.Application.Features.Media.Learner;

namespace BandUp.Application.Features.Reading;

/// <summary>
/// One row of the passage list: enough to choose a passage, never its questions.
/// </summary>
public sealed record PassageSummaryDto(
    Guid Id,
    string Title,
    int Version,
    DateTimeOffset? PublishedAt,
    int QuestionCount)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public ContentPhotoDto? Photo { get; init; }
}
