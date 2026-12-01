namespace BandUp.Application.Features.Dashboard.User;

public static class DashboardMetricRules
{
    public const string EstimatedScoreLabel = "estimated";
    public const int AccuracyDays = 30;
    public const int TrendWeeks = 8;
    public const int MistakePreviewLimit = 3;
    public const int NextActionLimit = 3;
    public const int AccuracyDecimalPlaces = 1;

    /// <summary>Use sums of marked questions, including unanswered questions in the denominator.</summary>
    public static decimal? AccuracyPercent(long correctAnswers, long totalQuestions)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(correctAnswers);
        ArgumentOutOfRangeException.ThrowIfNegative(totalQuestions);
        if (correctAnswers > totalQuestions)
        {
            throw new ArgumentOutOfRangeException(nameof(correctAnswers));
        }

        return totalQuestions == 0 ? null :
            Math.Round(100m * correctAnswers / totalQuestions, AccuracyDecimalPlaces, MidpointRounding.AwayFromZero);
    }
}
