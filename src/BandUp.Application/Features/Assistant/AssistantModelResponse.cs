using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BandUp.Application.Features.Assistant;

internal enum AssistantDraftRejection
{
    Schema,
    DraftLength,
    SegmentCount,
    SegmentLength,
    InvalidSpanId,
    UnknownSpanId,
    DuplicateSpanId,
    UnsupportedPeopleCount
}

public static class AssistantModelResponse
{
    public const string ClientKey = "assistant";
    public const string SchemaName = "assistant_answer_v3";
    internal const int MaxJsonCharacters = 16 * 1024;
    internal const int MaxSegments = 4;
    internal const int MaxSegmentCharacters = 400;
    internal const int MaxSpanIdCharacters = 32;

    // Keep the provider schema within the strict structured-output subset. Enforce size
    // limits and the relationship between status and segments when resolving the response.
    public static JsonElement Schema { get; } = JsonSerializer.Deserialize<JsonElement>("""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["status", "segments"],
          "properties": {
            "status": { "type": "string", "enum": ["answered", "noAnswer"] },
            "segments": {
              "type": "array",
              "items": { "type": "string" }
            }
          }
        }
        """);

    private static readonly JsonSerializerOptions StrictJson = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Renders text and citation locators exclusively from the request's server-defined spans.</summary>
    internal static bool TryResolve(string json, IReadOnlyDictionary<string, AssistantEvidenceSpan> spans,
        [NotNullWhen(true)] out AssistantAnswer? answer, [NotNullWhen(false)] out AssistantDraftRejection? rejection)
    {
        answer = null;
        rejection = AssistantDraftRejection.Schema;
        if (json.Length > MaxJsonCharacters)
        {
            rejection = AssistantDraftRejection.DraftLength;
            return false;
        }

        Draft? draft;
        try
        {
            draft = JsonSerializer.Deserialize<Draft>(json, StrictJson);
        }
        catch (JsonException)
        {
            return false;
        }

        if (draft is { Status: "noAnswer", Segments.Length: 0 })
        {
            answer = AssistantAnswer.NoAnswer();
            rejection = null;
            return true;
        }
        if (draft is not { Status: "answered", Segments: not null })
        {
            if (draft is { Status: "noAnswer", Segments.Length: > 0 })
            {
                rejection = AssistantDraftRejection.SegmentCount;
            }
            return false;
        }
        if (draft.Segments.Length is < 1 or > MaxSegments)
        {
            rejection = AssistantDraftRejection.SegmentCount;
            return false;
        }

        var citations = new List<AssistantCitation>(draft.Segments.Length);
        var cited = new HashSet<AssistantCitation>();
        var selectedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in draft.Segments)
        {
            if (id is not { Length: > 0 and <= MaxSpanIdCharacters } || string.IsNullOrWhiteSpace(id))
            {
                rejection = AssistantDraftRejection.InvalidSpanId;
                return false;
            }
            if (!spans.TryGetValue(id, out var span))
            {
                rejection = AssistantDraftRejection.UnknownSpanId;
                return false;
            }
            if (!selectedIds.Add(id))
            {
                rejection = AssistantDraftRejection.DuplicateSpanId;
                return false;
            }
            if (span.Length > MaxSegmentCharacters || span.WorkedSolution?.Length > MaxSegmentCharacters)
            {
                rejection = AssistantDraftRejection.SegmentLength;
                return false;
            }

            Append(span);
            if (span.WorkedSolution is { } solution)
            {
                Append(solution);
            }
            if (citations.Count > MaxSegments)
            {
                rejection = AssistantDraftRejection.SegmentCount;
                return false;
            }
        }

        answer = AssistantAnswer.FromCitations(citations.AsReadOnly());
        rejection = null;
        return true;

        void Append(AssistantEvidenceSpan span)
        {
            var citation = span.ToCitation();
            if (cited.Add(citation))
            {
                citations.Add(citation);
            }
        }
    }

    private sealed record Draft(string? Status, string?[]? Segments);
}
