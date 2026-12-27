using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Assistant;

internal static partial class AssistantQuestion
{
    internal const int MaxCharacters = 1024;
    private const string PeopleNouns = @"(?:people|persons?|participants?|students?|volunteers?|learners?|visitors?|adults?)";
    private const string Number = @"(?:[0-9][0-9,]*|no|zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|" +
        "thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|" +
        "ninety|hundred|thousand|million)";
    private static readonly string[] Framing =
    [
        "could you tell me ", "can you tell me ", "please tell me ", "i would like to know ",
        "i'd like to know ", "i’d like to know ", "could you explain ", "can you explain ", "please explain ",
    ];

    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "could", "do", "does", "for", "from",
        "how", "i", "in", "is", "it", "me", "of", "on", "or", "please", "tell", "that", "the", "this",
        "to", "was", "what", "when", "where", "which", "who", "why", "with", "would", "you",
    };

    private static readonly HashSet<string> GenericReferenceWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "they", "them", "their", "it", "its", "this", "that", "these", "those", "did", "had", "has",
        "have", "were", "will", "would", "study", "trial", "experiment", "test", "research", "report",
        "researchers", "participants", "group", "groups", "method", "approach", "intervention", "results",
        "result", "outcome", "effect", "benefit", "improvement", "advantage", "difference", "change",
        "improvements", "effects", "benefits", "outcomes", "evidence", "findings", "improved", "show",
        "showed", "prove", "proved", "find", "found", "happen", "happened", "work", "worked", "better",
        "check", "checked", "whether", "measure", "measured", "not", "didn", "t", "last", "lasted", "persist",
        "persisted", "continue", "continued", "remain", "remained", "still", "long", "well", "later",
        "after", "before", "end", "ended", "over", "time", "follow", "up", "longer", "term",
    };

    internal static Error? Validate(string? question)
    {
        if (question is null || question.Length > MaxCharacters || string.IsNullOrWhiteSpace(question))
        {
            return Invalid($"Enter a question of at most {MaxCharacters} UTF-16 code units.");
        }

        bool latin = false;
        bool otherScript = false;
        ReadOnlySpan<char> remaining = question.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out Rune rune, out int consumed) != OperationStatus.Done ||
                (Rune.IsControl(rune) && rune.Value is not ('\t' or '\n' or '\r')))
            {
                return Invalid("The question contains invalid characters.");
            }
            if (Rune.IsLetter(rune))
            {
                if (IsLatin(rune))
                {
                    latin = true;
                }
                else
                {
                    otherScript = true;
                }
            }
            remaining = remaining[consumed..];
        }

        if (otherScript && (!latin || Words().Matches(question).All(match =>
            !IsLatin(Rune.GetRuneAt(match.Value, 0)) ||
            match.Value.Equals("IELTS", StringComparison.OrdinalIgnoreCase) ||
            match.Value.Equals("TFNG", StringComparison.OrdinalIgnoreCase))))
        {
            return AssistantErrors.UnsupportedLanguage();
        }
        return latin ? null : Invalid("Enter a question containing words.");
    }

    internal static Error Invalid(string message) =>
        Error.Validation(new Dictionary<string, string[]> { ["question"] = [message] });

    internal static string Rewrite(string original)
    {
        string text = original.Trim();
        var prefix = Framing.FirstOrDefault(prefix => text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (prefix is not null)
        {
            string rest = text[prefix.Length..].TrimStart();
            if (Words().IsMatch(rest))
            {
                text = rest;
            }
        }

        string rewritten = TermsOrQuotes().Replace(text, match => match.Groups["alias"].Success
            ? "True/False/Not Given"
            : match.Value);
        return rewritten == original.Trim() ? original : rewritten;
    }

    // This signal only decides whether a second retrieval might help. Semantic evidence may paraphrase the question.
    internal static bool HasTopicOverlap(string query, IEnumerable<string> excerpts)
    {
        var terms = Words().Matches(query).Select(match => match.Value)
            .Where(word => !CommonWords.Contains(word)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return terms.Count == 0 || excerpts.Any(text => Words().Matches(text).Any(match => terms.Contains(match.Value)));
    }

    // Narrow guard for explicit people-count questions. A number of objects is insufficient.
    // The prompt still decides which study and population the question refers to.
    internal static bool LacksRequestedPeopleCount(string question, IReadOnlyList<AssistantCitation> citations) =>
        PeopleCountQuestion().IsMatch(Rewrite(question).TrimStart()) &&
        !citations.Any(citation => ExplicitPeopleCount().IsMatch(citation.Excerpt));

    // This guard only covers questions whose references and outcome terms are all generic.
    // A concrete topic or named entity keeps the usual evidence-based answerability check.
    internal static bool HasUnanchoredReference(string question)
    {
        string text = Rewrite(question);
        return UnanchoredReference().IsMatch(text) && !text.Any(char.IsDigit) &&
            Words().Matches(text).All(word => CommonWords.Contains(word.Value) || GenericReferenceWords.Contains(word.Value));
    }

    private static bool IsLatin(Rune rune) => rune.Value is <= 0x024F or >= 0x1D00 and <= 0x1EFF
        or >= 0x2C60 and <= 0x2C7F or >= 0xA720 and <= 0xA7FF or >= 0xAB30 and <= 0xAB6F
        or >= 0xFF21 and <= 0xFF3A or >= 0xFF41 and <= 0xFF5A or >= 0x10780 and <= 0x107BF
        or >= 0x1DF00 and <= 0x1DFFF;

    [GeneratedRegex(@"\p{L}[\p{L}\p{M}\p{Nd}]*", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    [GeneratedRegex(@"\b(?:they|them|it|this|that|these|those|the\s+(?:study|trial|experiment|research|report|test|group|results?|outcomes?|effects?|benefits?|improvements?|advantages?|intervention))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnanchoredReference();

    [GeneratedRegex(@"^how\s+many\s+" + PeopleNouns + @"\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PeopleCountQuestion();

    [GeneratedRegex(@"\b" + Number + @"\s+(?:(?:adult|eligible|local|student)\s+)?" + PeopleNouns + @"\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitPeopleCount();

    [GeneratedRegex(""" "[^"\r\n]*"? | “[^”\r\n]*”? | (?<![\p{L}\p{N}])'[^'\r\n]*' | ‘[^’\r\n]*’ | (?<![\p{L}\p{M}\p{N}_'’\-])(?<alias>TFNG|T\s*/\s*F\s*/\s*NG)(?![\p{L}\p{M}\p{N}_'’\-]) """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
    private static partial Regex TermsOrQuotes();
}
