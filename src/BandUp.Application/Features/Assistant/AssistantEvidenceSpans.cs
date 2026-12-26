using System.Text.RegularExpressions;
using BandUp.Application.Features.Search;

namespace BandUp.Application.Features.Assistant;

internal enum AssistantEvidenceKind { Passage, Instruction, ExampleContext, WorkedSolution, ParaphraseExample }

internal sealed record AssistantEvidenceSpan(SearchCandidate Candidate, int Start, int Length, AssistantEvidenceKind Kind,
    AssistantEvidenceSpan? WorkedSolution = null)
{
    internal string Text => Candidate.Chunk.Text.Substring(Start, Length);

    internal AssistantCitation ToCitation()
    {
        var chunk = Candidate.Chunk;
        var location = chunk.Citation with { Start = checked(chunk.Citation.Start + Start), Length = Length };
        return new(chunk.Source, Candidate.SourceRevision, location, Text);
    }
}

internal static partial class AssistantEvidenceSpans
{
    // Limit ID overhead for unusually fragmented text. The remainder is still exposed in bounded units.
    private const int MaxSentenceBoundariesPerChunk = 24;

    internal static IReadOnlyDictionary<string, AssistantEvidenceSpan> Create(IReadOnlyDictionary<string, SearchCandidate> candidates,
        IReadOnlyDictionary<Guid, string> lessonBodies)
    {
        var spans = new Dictionary<string, AssistantEvidenceSpan>(StringComparer.Ordinal);
        foreach (var candidate in candidates.Values)
        {
            var chunk = candidate.Chunk;
            string text = chunk.Text;
            if (chunk.Source.Kind == SearchSourceKind.ReadingPassage)
            {
                AddSentences(0, text.Length, AssistantEvidenceKind.Passage);
            }
            else if (chunk.Citation.Field == SearchCitationField.Example)
            {
                if (text.Length <= AssistantModelResponse.MaxSegmentCharacters)
                {
                    AddSpan(0, text.Length, AssistantEvidenceKind.ParaphraseExample);
                }
                else
                {
                    AddSentences(0, text.Length, AssistantEvidenceKind.ParaphraseExample);
                }
            }
            else if (chunk.Citation.Field == SearchCitationField.Body && lessonBodies.TryGetValue(chunk.Source.Id, out string? body))
            {
                int offset = chunk.Citation.Start;
                foreach (var region in LessonRegions(body))
                {
                    int start = Math.Max(0, region.Start - offset);
                    int end = Math.Min(text.Length, region.End - offset);
                    if (start >= end)
                    {
                        continue;
                    }

                    if (region.Kind == AssistantEvidenceKind.WorkedSolution)
                    {
                        if (region.Start >= offset && region.End - offset <= text.Length &&
                            end - start <= AssistantModelResponse.MaxSegmentCharacters)
                        {
                            AddSpan(start, end, region.Kind);
                        }
                        continue;
                    }
                    AssistantEvidenceSpan? solution = null;
                    if (region.SolutionEnd is { } solutionEnd)
                    {
                        if (region.Start < offset || solutionEnd - offset > text.Length ||
                            solutionEnd - region.Start > AssistantModelResponse.MaxSegmentCharacters)
                        {
                            continue;
                        }
                        solution = new(candidate, start, solutionEnd - region.Start, AssistantEvidenceKind.WorkedSolution);
                    }
                    AddSentences(start, end, region.Kind, solution);
                }
            }

            void AddSentences(int start, int end, AssistantEvidenceKind kind, AssistantEvidenceSpan? solution = null)
            {
                int ordinal = 0;
                int regionStart = start;
                foreach (var boundary in SentenceBoundaries().EnumerateMatches(text.AsSpan(start, end - start)))
                {
                    if (ordinal >= MaxSentenceBoundariesPerChunk)
                    {
                        break;
                    }
                    Append(regionStart + boundary.Index);
                }
                Append(end);

                void Append(int boundary)
                {
                    while (start < boundary)
                    {
                        if (char.IsWhiteSpace(text[start]))
                        {
                            start++;
                            continue;
                        }

                        int cut = Math.Min(boundary, start + AssistantModelResponse.MaxSegmentCharacters);
                        if (cut < boundary)
                        {
                            // Prefer a word boundary and keep Unicode scalars intact.
                            int space = cut;
                            while (space > start && !char.IsWhiteSpace(text[space]))
                            {
                                space--;
                            }
                            if (space > start)
                            {
                                cut = space;
                            }
                            else if (char.IsLowSurrogate(text[cut]) && char.IsHighSurrogate(text[cut - 1]))
                            {
                                cut--;
                            }
                        }
                        int trimmed = cut;
                        while (trimmed > start && char.IsWhiteSpace(text[trimmed - 1]))
                        {
                            trimmed--;
                        }
                        AddSpan(start, trimmed, kind, solution);
                        ordinal++;
                        start = cut;
                    }
                }
            }

            void AddSpan(int start, int end, AssistantEvidenceKind kind,
                AssistantEvidenceSpan? solution = null)
            {
                spans.Add(FormattableString.Invariant($"s{spans.Count + 1}"), new(candidate, start, end - start, kind, solution));
            }
        }
        return spans;
    }

    private static IEnumerable<(int Start, int End, AssistantEvidenceKind Kind, int? SolutionEnd)> LessonRegions(string body)
    {
        int start = 0;
        foreach (Match boundary in LessonParagraphBoundaries().Matches(body))
        {
            foreach (var region in Classify(start, boundary.Index))
            {
                yield return region;
            }
            start = boundary.Index + boundary.Length;
        }
        foreach (var region in Classify(start, body.Length))
        {
            yield return region;
        }

        IEnumerable<(int Start, int End, AssistantEvidenceKind Kind, int? SolutionEnd)> Classify(int from, int to)
        {
            string paragraph = body[from..to].Trim();
            if (paragraph.Length == 0)
            {
                yield break;
            }
            from += to - from - body.AsSpan(from, to - from).TrimStart().Length;
            to = from + paragraph.Length;
            var exercise = ExerciseHeading().Match(paragraph);
            var options = OptionLine().Match(paragraph);
            var solution = SolutionHeading().Match(paragraph);
            if (!exercise.Success && !options.Success && !solution.Success && !paragraph.Contains("___", StringComparison.Ordinal))
            {
                yield return (from, to, AssistantEvidenceKind.Instruction, null);
                yield break;
            }

            // Only the authored, complete self-check format is selectable. Classify the canonical body
            // so a retrieval slice starting mid-option cannot lose its exercise context.
            if (!exercise.Success || exercise.Index != 0 || !options.Success || !solution.Success || options.Index >= solution.Index)
            {
                yield break;
            }
            var optionLabels = OptionLabel().Matches(paragraph[options.Index..solution.Index])
                .Select(match => match.Groups[1].Value).ToArray();
            var answerLabels = SolutionEntry().Matches(paragraph[(solution.Index + solution.Length)..])
                .Select(match => match.Groups[1].Value);
            if (optionLabels.Length < 2 || !optionLabels.SequenceEqual(answerLabels) ||
                OptionLabel().IsMatch(paragraph[..options.Index]))
            {
                yield break;
            }
            yield return (from, from + options.Index, AssistantEvidenceKind.ExampleContext, to);
            yield return (from, to, AssistantEvidenceKind.WorkedSolution, null);
        }
    }

    [GeneratedRegex(@"\r?\n[^\S\r\n]*\r?\n|(?m)(?=^#{1,6}[ \t])", RegexOptions.CultureInvariant)]
    private static partial Regex LessonParagraphBoundaries();

    [GeneratedRegex(@"^[ \t]*(?:#{1,6}[ \t]+)?(?:self[- ]check(?:[ \t]+passage)?|exercise|practice[ \t]+questions?)[ \t]*:",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExerciseHeading();

    [GeneratedRegex(@"^[ \t]*[A-Z][.)](?=[ \t])", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex OptionLine();

    [GeneratedRegex(@"(?<!\S)([A-Z])[.)](?=[ \t])", RegexOptions.CultureInvariant)]
    private static partial Regex OptionLabel();

    [GeneratedRegex(@"^[ \t]*(?:answers?|solutions?)[ \t]*:[ \t]*",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SolutionHeading();

    [GeneratedRegex(@"(?:^|[;.!?])\s*([A-Z])[.)]?[ \t]+(?=\w)", RegexOptions.CultureInvariant)]
    private static partial Regex SolutionEntry();

    // Skip initial-style labels such as "A." and leave all intervening whitespace in the canonical chunk.
    [GeneratedRegex("""(?<=[!?])(?=\s)|(?<=\.)(?<!\b[A-Z0-9]\.)(?=\s)|(?<=[.!?]["”’])(?=\s)|(?<=\n)|(?<=\r)(?!\n)""",
        RegexOptions.CultureInvariant)]
    private static partial Regex SentenceBoundaries();
}
