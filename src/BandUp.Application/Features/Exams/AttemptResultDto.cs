using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams;

/// <summary>
/// The outcome of a submitted attempt. The score and the band are the stored ones, never
/// recomputed, so the same attempt always shows the same result. <see cref="ApproxBand"/> is an
/// estimate and must be shown with that label. <see cref="TimeSpentSeconds"/> never exceeds
/// <see cref="DurationSeconds"/>, even when the submission arrived in the grace period.
/// <see cref="PassageBody"/> and <see cref="PassageVersion"/> identify the text the learner saw.
/// </summary>
public sealed record AttemptResultDto(
    Guid AttemptId,
    Guid PassageId,
    string PassageTitle,
    int RawScore,
    int TotalQuestions,
    decimal? ApproxBand,
    DateTimeOffset SubmittedAt,
    int TimeSpentSeconds,
    int DurationSeconds,
    IReadOnlyList<QuestionResultDto> Questions,
    string PassageBody,
    int PassageVersion)
{
    public IReadOnlyList<QuestionTypePerformanceDto> QuestionTypePerformance { get; init; } = [];

    public IReadOnlyList<ErrorPatternCountDto> ErrorPatterns { get; init; } = [];

    public static AttemptResultDto From(
        Attempt attempt,
        AttemptResultPassage passage,
        IReadOnlyList<QuestionReview> review,
        IReadOnlyDictionary<QuestionType, Guid> lessonsByType,
        IReadOnlyDictionary<Guid, IReadOnlyList<ParaphrasePairDto>> paraphrasesByQuestion)
    {
        ArgumentNullException.ThrowIfNull(attempt);

        Dictionary<Guid, AttemptAnswer> answers = attempt.Answers.ToDictionary(answer => answer.QuestionId);

        QuestionResultDto[] questions =
        [
            .. review.Select(item =>
            {
                answers.TryGetValue(item.QuestionId, out AttemptAnswer? answer);
                bool isCorrect = answer?.IsCorrect == true;

                IReadOnlyList<ParaphrasePairDto> pairs =
                    paraphrasesByQuestion.TryGetValue(item.QuestionId, out IReadOnlyList<ParaphrasePairDto>? found)
                        ? found
                        : Array.Empty<ParaphrasePairDto>();

                return new QuestionResultDto(
                    item.QuestionId,
                    item.Type,
                    item.Prompt,
                    item.SortOrder,
                    answer?.SelectedAnswer,
                    isCorrect,
                    item.CorrectAnswer,
                    item.Explanation,
                    item.EvidenceSentence,
                    item.UnspecifiedPart,
                    !isCorrect && lessonsByType.TryGetValue(item.Type, out Guid lessonId) ? lessonId : null,
                    pairs)
                {
                    ErrorPattern = ReadingErrorClassifier.Classify(
                        item.Type, item.CorrectAnswer, answer?.SelectedAnswer, isCorrect),
                    MisleadingSentence = item.MisleadingSentence,
                };
            }),
        ];

        QuestionTypePerformanceDto[] performance =
        [
            .. questions.GroupBy(question => question.Type).OrderBy(group => group.Key).Select(group =>
            {
                int total = group.Count();
                int correct = group.Count(question => question.IsCorrect);
                int unanswered = group.Count(question => question.ErrorPattern == ReadingErrorPattern.Unanswered);
                decimal accuracy = Math.Round(100m * correct / total, 1, MidpointRounding.AwayFromZero);

                return new QuestionTypePerformanceDto(
                    group.Key, total, correct, total - correct - unanswered, unanswered, accuracy);
            }),
        ];

        ErrorPatternCountDto[] errorPatterns =
        [
            .. from question in questions
               where question.ErrorPattern.HasValue
               group question by (question.Type, question.ErrorPattern) into errors
               orderby errors.Key.Type, errors.Key.ErrorPattern
               select new ErrorPatternCountDto(errors.Key.Type, errors.Key.ErrorPattern!.Value, errors.Count()),
        ];

        DateTimeOffset submittedAt = attempt.SubmittedAt ?? attempt.ExpiresAt;
        int durationSeconds = (int)Math.Round((attempt.ExpiresAt - attempt.StartedAt).TotalSeconds);
        int timeSpentSeconds = Math.Clamp(
            (int)Math.Round((submittedAt - attempt.StartedAt).TotalSeconds),
            0,
            durationSeconds);

        return new AttemptResultDto(
            attempt.Id,
            attempt.PassageId,
            passage.Title,
            attempt.RawScore ?? 0,
            attempt.TotalQuestions ?? 0,
            attempt.ApproxBand,
            submittedAt,
            timeSpentSeconds,
            durationSeconds,
            questions,
            passage.Body,
            passage.Version)
        {
            QuestionTypePerformance = performance,
            ErrorPatterns = errorPatterns,
        };
    }
}

public sealed record QuestionTypePerformanceDto(
    QuestionType QuestionType,
    int TotalQuestions,
    int CorrectCount,
    int IncorrectAnsweredCount,
    int UnansweredCount,
    decimal AccuracyPercent);

public sealed record ErrorPatternCountDto(QuestionType QuestionType, ReadingErrorPattern Pattern, int Count);
