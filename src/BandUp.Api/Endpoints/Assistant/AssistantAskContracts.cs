using System.Text.Json;
using System.Text.Json.Serialization;
using BandUp.Application.Features.Assistant;

namespace BandUp.Api.Endpoints.Assistant;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantAskRequest(string? Question);

public sealed record AssistantAskResponse(string Status, string Answer, IReadOnlyList<AssistantCitationResponse> Citations)
{
    public static AssistantAskResponse From(AssistantAnswer result) => new(
        result.Outcome == AssistantOutcome.Answered ? "answered" : "noAnswer",
        result.Answer,
        result.Citations.Select(citation => new AssistantCitationResponse(
            JsonNamingPolicy.CamelCase.ConvertName(citation.Source.Kind.ToString()),
            citation.Source.Id,
            citation.SourceRevision,
            JsonNamingPolicy.CamelCase.ConvertName(citation.Location.Field.ToString()),
            citation.Location.ExampleId,
            citation.Location.Start,
            citation.Location.Length,
            citation.Excerpt)).ToArray());
}

public sealed record AssistantCitationResponse(
    string SourceKind,
    Guid SourceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? SourceRevision,
    string Field,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? ExampleId,
    int Start,
    int Length,
    string Excerpt);
