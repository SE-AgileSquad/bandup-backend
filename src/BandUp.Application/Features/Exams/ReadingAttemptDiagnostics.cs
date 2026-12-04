using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams;

internal sealed record ReadingAttemptDiagnostics(
    IReadOnlyList<QuestionTypePerformanceDto> QuestionTypePerformance,
    IReadOnlyList<ErrorPatternCountDto> ErrorPatterns)
{
    public static ReadingAttemptDiagnostics From(
        IEnumerable<(QuestionType Type, bool IsCorrect, ReadingErrorPattern? ErrorPattern)> outcomes)
    {
        var questions = outcomes.ToArray();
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

        return new(performance, errorPatterns);
    }
}
