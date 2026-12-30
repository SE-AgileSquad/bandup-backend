using BandUp.Domain.Exams;

namespace BandUp.Domain.Listening;

/// <summary>Shared policy for accepted text keys and learner Sentence Completion answers.</summary>
public static class ListeningAnswerText
{
    public static string Normalize(string? value) => AnswerMatcher.Normalize(value);

    public static bool IsValidLimit(int maxWords, int maxNumbers) =>
        new AnswerWordLimit(maxWords, maxNumbers).IsValid();

    public static bool IsWithinLimit(string? value, int maxWords, int maxNumbers) =>
        new AnswerWordLimit(maxWords, maxNumbers).Allows(value);

    public static bool MatchesAcceptedAnswer(
        string? value, IReadOnlyList<string> acceptedAnswers, int maxWords, int maxNumbers)
    {
        ArgumentNullException.ThrowIfNull(acceptedAnswers);
        if (!IsWithinLimit(value, maxWords, maxNumbers))
        {
            return false;
        }

        string normalized = Normalize(value);
        return acceptedAnswers.Any(answer => string.Equals(normalized, Normalize(answer), StringComparison.Ordinal));
    }
}
