using System.Text.RegularExpressions;
using BandUp.Application.Features.Dashboard.User;
using BandUp.Application.Features.Exams;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Assistant;

internal sealed record AssistantPattern(ReadingErrorPattern Pattern, int Count);
internal sealed record AssistantQuestionTypeContext(QuestionType QuestionType, decimal AccuracyPercent,
    IReadOnlyList<AssistantPattern> ErrorPatterns);

internal sealed partial class AssistantLearnerContext(IExamDashboardQueries exams, IAttemptQueries attempts, TimeProvider clock)
{
    private const int MinimumQuestions = 3;
    private const int MaxPatternsPerType = 2;

    internal async Task<AssistantQuestionTypeContext[]> ReadAsync(Guid learner, string question, CancellationToken ct)
    {
        bool tfng = Tfng().IsMatch(question);
        bool completion = Completion().IsMatch(question);
        if (!tfng && !completion)
        {
            return [];
        }

        var now = clock.GetUtcNow();
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var counts = await exams.GetAccuracyAsync(learner, today.AddDays(1 - DashboardMetricRules.AccuracyDays),
            today.AddDays(1), now, ct);
        var relevant = counts.ByQuestionType.Where(row => row.TotalQuestions >= MinimumQuestions &&
            (row.QuestionType == QuestionType.TrueFalseNotGiven && tfng ||
             row.QuestionType == QuestionType.SentenceCompletion && completion))
            .OrderBy(row => row.QuestionType).ToArray();
        if (relevant.Length == 0)
        {
            return [];
        }

        var latest = await attempts.GetDashboardSummaryAsync(learner, now, ct);
        return [.. relevant.Select(row => new AssistantQuestionTypeContext(row.QuestionType,
            DashboardMetricRules.AccuracyPercent(row.CorrectAnswers, row.TotalQuestions)!.Value,
            [.. latest.ErrorPatterns.Where(pattern => pattern.QuestionType == row.QuestionType && pattern.Count > 0)
                .OrderByDescending(pattern => pattern.Count).ThenBy(pattern => pattern.Pattern).Take(MaxPatternsPerType)
                .Select(pattern => new AssistantPattern(pattern.Pattern, pattern.Count))]))];
    }

    [GeneratedRegex(@"\b(?:TFNG|T\s*/\s*F\s*/\s*NG|not\s+given)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Tfng();

    [GeneratedRegex(@"\b(?:sentence[\s-]+completion|complete\s+the\s+sentences?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Completion();
}
