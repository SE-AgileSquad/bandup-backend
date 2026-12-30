using System.Text.Json.Serialization;
using BandUp.Application.Features.Learning;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams.Mistakes;

public enum MistakePracticeStatus { NotPracticed, NeedsPractice, AnsweredCorrectly }

public sealed record MistakePracticeProgress(
    MistakePracticeStatus Status, int RetryCount, int CorrectRetryCount, DateTimeOffset? LastRetriedAt)
{
    public static MistakePracticeProgress From(
        int retryCount, int correctRetryCount, DateTimeOffset? lastRetriedAt, bool? lastIsCorrect) =>
        new(lastIsCorrect switch
        {
            true => MistakePracticeStatus.AnsweredCorrectly,
            false => MistakePracticeStatus.NeedsPractice,
            null => MistakePracticeStatus.NotPracticed,
        }, retryCount, correctRetryCount, lastRetriedAt);
}

public sealed record MistakeItem(
    Guid AttemptId, Guid QuestionId, string PassageTitle, QuestionType QuestionType,
    ReadingErrorPattern? OriginalErrorPattern, DateTimeOffset SubmittedAt, MistakePracticeProgress Progress);

public sealed record MistakeDetail(
    Guid AttemptId, Guid QuestionId, Guid PassageId, int PassageVersion, string PassageTitle,
    string PassageBody, QuestionType QuestionType, string Prompt, MistakePracticeProgress Progress)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<QuestionOption>? Options { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnswerWordLimit? WordLimit { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HeadingLayout? HeadingLayout { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? HeadingGroupId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ParagraphId { get; init; }
}

public sealed record MistakeRetryOutcome(
    Guid Id, Guid AttemptId, Guid QuestionId, string SelectedAnswer, bool IsCorrect, DateTimeOffset RetriedAt,
    string CorrectAnswer, string? Explanation, string? EvidenceSentence, string? UnspecifiedPart,
    ReadingErrorPattern? ErrorPattern)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CorrectOptionId { get; init; }
}

public sealed record MistakeRetryResult(
    MistakeRetryOutcome Retry, MistakePracticeProgress Progress, Guid? RelatedLessonId,
    LessonRecommendationDto? Recommendation);
