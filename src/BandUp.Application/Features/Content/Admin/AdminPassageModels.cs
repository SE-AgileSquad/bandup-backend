using System.Text.Json.Serialization;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Application.Features.Media.Admin;

namespace BandUp.Application.Features.Content.Admin;

public sealed record PassageInput(string Title, string Body, string SourceNote, string UsageBasis, int? DurationMinutes = null,
    HeadingLayout? HeadingLayout = null);

public sealed record PassageSummary(
    Guid Id, string Title, PassageStatus Status, int Version, DateTimeOffset? PublishedAt,
    int QuestionCount, DateTimeOffset? UpdatedAt, int DurationMinutes, PhotoDetails? Photo);

public sealed record PassageDetails(
    Guid Id,
    string Title,
    string Body,
    string SourceNote,
    string UsageBasis,
    PassageStatus Status,
    int Version,
    Guid? PreviousVersionId,
    Guid CreatedBy,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<QuestionDetails> Questions,
    DateTimeOffset? UpdatedAt,
    bool CanCreateRevision,
    PassagePublicationReadiness PublishReadiness,
    int DurationMinutes, PhotoDetails? Photo)
{
    public bool IsReadOnly => Status != PassageStatus.Draft;
    public int WordCount => Body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeadingLayout? HeadingLayout { get; init; }
}

public sealed record QuestionDetails(
    Guid Id,
    Guid PassageId,
    QuestionType Type,
    string Prompt,
    int SortOrder,
    QuestionStatus Status,
    string? Explanation,
    string? EvidenceSentence,
    string? MisleadingSentence,
    string? UnspecifiedPart,
    AnswerKeyDetails? AnswerKey,
    IReadOnlyList<Guid> VocabularyIds)
{
    public Guid? LessonId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<QuestionOption>? Options { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnswerWordLimit? WordLimit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? HeadingGroupId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ParagraphId { get; init; }
}

public sealed record AnswerKeyDetails(
    string CorrectAnswer, IReadOnlyList<string> AcceptedVariants, Guid? VerifiedBy, DateTimeOffset? VerifiedAt)
{
    public bool IsVerified => VerifiedBy.HasValue && VerifiedAt.HasValue;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CorrectOptionId { get; init; }
}
