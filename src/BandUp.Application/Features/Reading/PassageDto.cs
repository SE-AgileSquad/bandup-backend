using System.Text.Json.Serialization;
using BandUp.Application.Features.Media.Learner;

namespace BandUp.Application.Features.Reading;

public sealed record PassageDto(
    Guid Id,
    string Title,
    string Body,
    int Version,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<QuestionDto> Questions)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public ContentPhotoDto? Photo { get; init; }
}
