using System.Text.RegularExpressions;

namespace BandUp.Domain.Exams;

public sealed partial record AnswerWordLimit(int MaxWords, int MaxNumbers)
{
    internal const string NumberSeparatorPattern = "[.,:/-]";

    public bool IsValid() =>
        MaxWords is >= 0 and <= 3 && MaxNumbers is >= 0 and <= 1 && MaxWords + MaxNumbers > 0;

    public bool Allows(string? value)
    {
        string normalized = AnswerMatcher.Normalize(value);
        if (!IsValid() || normalized.Length == 0)
        {
            return false;
        }

        int words = 0;
        int numbers = 0;
        foreach (string token in normalized.Split(' '))
        {
            if (IsNumber(token))
            {
                numbers++;
            }
            else
            {
                words++;
            }
        }

        return words <= MaxWords && numbers <= MaxNumbers;
    }

    internal static bool IsNumber(string token) => NumberToken().IsMatch(token);

    [GeneratedRegex(@"\A[0-9]+(?:" + NumberSeparatorPattern + @"[0-9]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberToken();
}
