using System.Text.Json.Serialization;
using BandUp.Application.Features.Exams;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Learning;

public enum LessonRecommendationAction { Learn, Review }
public enum LessonRecommendationReason { ExactPattern, QuestionTypeFallback, StarterFallback, MistakeAfterCompletion, QuestionMapping }

public sealed record LessonRecommendationDto(
    Guid LessonId, QuestionType QuestionType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ReadingErrorPattern? ErrorPattern,
    LessonRecommendationAction Action, LessonRecommendationReason ReasonCode, bool IsCompleted);

internal static class LessonRecommendationPolicy
{
    public static bool SupportsPattern(QuestionType type, ReadingErrorPattern pattern) => (type, pattern) switch
    {
        (QuestionType.TrueFalseNotGiven, ReadingErrorPattern.TrueAsFalse or ReadingErrorPattern.TrueAsNotGiven
            or ReadingErrorPattern.FalseAsTrue or ReadingErrorPattern.FalseAsNotGiven
            or ReadingErrorPattern.NotGivenAsTrue or ReadingErrorPattern.NotGivenAsFalse
            or ReadingErrorPattern.InvalidTfngAnswer) => true,
        (QuestionType.SentenceCompletion, ReadingErrorPattern.IncorrectCompletion) => true,
        _ => false,
    };

    public static (Guid? RelatedLessonId, LessonRecommendationDto? Recommendation) ForMistake(
        QuestionType type, ReadingErrorPattern? pattern, DateTimeOffset submittedAt,
        IReadOnlyList<LessonDashboardMappingDto> mappings, Guid? questionId = null)
    {
        if (questionId.HasValue)
        {
            mappings = mappings.Where(mapping => mapping.QuestionId == questionId).ToArray();
        }
        Guid? contextualLesson = null;
        foreach (var candidate in Candidates(type, pattern is { } observed ? [observed] : [], mappings))
        {
            contextualLesson ??= candidate.Mapping.LessonId;
            if (Recommend(candidate.Mapping, candidate.Pattern, submittedAt) is { } recommendation)
            {
                return (recommendation.LessonId, recommendation);
            }
        }

        return (contextualLesson, null);
    }

    public static (string Title, LessonRecommendationDto Recommendation)? ForDashboard(
        AttemptDashboardSummaryDto exams, LessonDashboardProgressDto progress)
    {
        if (exams.LatestMistakeAt is { } submittedAt)
        {
            var types = exams.QuestionTypePerformance
                .Where(type => type.IncorrectAnsweredCount + type.UnansweredCount > 0)
                .OrderByDescending(type => (type.IncorrectAnsweredCount + type.UnansweredCount)
                    / (type.TotalQuestions + 2m))
                .ThenBy(type => type.QuestionType);

            foreach (QuestionTypePerformanceDto type in types)
            {
                var patterns = exams.ErrorPatterns.Where(row => row.QuestionType == type.QuestionType)
                    .OrderByDescending(row => row.Count).ThenBy(row => row.Pattern).Select(row => row.Pattern);
                foreach (var candidate in Candidates(type.QuestionType, patterns, progress.MappedLessons.Where(mapping => mapping.QuestionId is null || exams.MistakeQuestionIds.Contains(mapping.QuestionId.Value)).ToArray()))
                {
                    if (Recommend(candidate.Mapping, candidate.Pattern, submittedAt) is { } recommendation)
                    {
                        return (candidate.Mapping.Title, recommendation);
                    }
                }
            }
        }

        return progress.Starter is { } starter
            ? (starter.Title, new LessonRecommendationDto(starter.Id, starter.QuestionType, null,
                LessonRecommendationAction.Learn, LessonRecommendationReason.StarterFallback, false))
            : null;
    }

    private static IEnumerable<(LessonDashboardMappingDto Mapping, ReadingErrorPattern? Pattern)> Candidates(
        QuestionType type, IEnumerable<ReadingErrorPattern> patterns, IReadOnlyList<LessonDashboardMappingDto> mappings)
    {
        var candidates = patterns.Where(pattern => SupportsPattern(type, pattern))
            .Select(pattern => (Key: (string?)pattern.ToString(), Pattern: (ReadingErrorPattern?)pattern))
            .Append((Key: (string?)null, Pattern: (ReadingErrorPattern?)null))
            .SelectMany(candidate => mappings.Where(mapping => mapping.QuestionType == type && mapping.ErrorPattern == candidate.Key)
                .Select(mapping => (Mapping: mapping, candidate.Pattern)));

        return candidates.Where(candidate => candidate.Mapping is not null)
            .Select(candidate => (Mapping: candidate.Mapping!, candidate.Pattern))
            .DistinctBy(candidate => candidate.Mapping.LessonId);
    }

    private static LessonRecommendationDto? Recommend(
        LessonDashboardMappingDto mapping, ReadingErrorPattern? pattern, DateTimeOffset submittedAt)
    {
        if (mapping.CompletedAt is { } completedAt)
        {
            return submittedAt > completedAt
                ? new(mapping.LessonId, mapping.QuestionType, pattern,
                    LessonRecommendationAction.Review, LessonRecommendationReason.MistakeAfterCompletion, true)
                : null;
        }

        return new(mapping.LessonId, mapping.QuestionType, pattern, LessonRecommendationAction.Learn,
            mapping.QuestionId.HasValue ? LessonRecommendationReason.QuestionMapping :
                pattern.HasValue ? LessonRecommendationReason.ExactPattern : LessonRecommendationReason.QuestionTypeFallback,
            false);
    }
}
