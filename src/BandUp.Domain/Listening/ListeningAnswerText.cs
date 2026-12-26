using System.Text.RegularExpressions;
using BandUp.Domain.Exams;

namespace BandUp.Domain.Listening;

/// <summary>Shared policy for accepted text keys and learner Sentence Completion answers.</summary>
public static partial class ListeningAnswerText
{
    public static string Normalize(string? value) => AnswerMatcher.Normalize(value);

    public static bool IsValidLimit(int maxWords, int maxNumbers) =>
        maxWords is >= 0 and <= 3 && maxNumbers is >= 0 and <= 1 && maxWords + maxNumbers > 0;

    public static bool IsWithinLimit(string? value, int maxWords, int maxNumbers)
    {
        if (!IsValidLimit(maxWords, maxNumbers))
        {
            return false;
        }

        string normalized = Normalize(value);
        if (normalized.Length == 0)
        {
            return false;
        }

        int words = 0;
        int numbers = 0;
        foreach (string token in normalized.Split(' '))
        {
            if (NumberToken().IsMatch(token))
            {
                numbers++;
            }
            else
            {
                words++;
            }
        }

        return words <= maxWords && numbers <= maxNumbers;
    }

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

    [GeneratedRegex(@"\A[0-9]+(?:[.,:/-][0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberToken();
}
