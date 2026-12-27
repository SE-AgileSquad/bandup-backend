using System.Text.RegularExpressions;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Assistant;

internal static partial class AssistantTeachingGuidance
{
    // Match authored instructional steps in one selected chunk. Leave the answer to the model
    // when the lesson does not supply the complete set or the learner asks for something else.
    private static readonly string[] TfngRules = ["Choose True when ", "Choose False when ", "Choose Not Given when "];
    private static readonly string[] CompletionRules = ["Use the surrounding words to find an equivalent idea",
        "Predict the grammatical form", "Read the full completed sentence to make sure it expresses the same fact"];

    internal static AssistantAnswer Prioritize(string question, IReadOnlyList<AssistantQuestionTypeContext> context,
        IReadOnlyDictionary<string, AssistantEvidenceSpan> evidence, AssistantAnswer answer)
    {
        if (answer.Outcome != AssistantOutcome.Answered || context is not [var learner])
        {
            return answer;
        }

        var pattern = learner.ErrorPatterns.FirstOrDefault()?.Pattern;
        int first = pattern switch
        {
            ReadingErrorPattern.FalseAsNotGiven or ReadingErrorPattern.FalseAsTrue => 1,
            ReadingErrorPattern.NotGivenAsFalse or ReadingErrorPattern.NotGivenAsTrue => 2,
            ReadingErrorPattern.IncorrectCompletion => 1,
            _ => 0,
        };
        if (learner.QuestionType == QuestionType.TrueFalseNotGiven && first > 0 &&
            PrioritizeWorkedExample(evidence.Values, answer, first == 2) is { } worked)
        {
            return worked;
        }

        if (SpecificOrCompoundRequest().IsMatch(question))
        {
            return answer;
        }
        string[]? rules = learner.QuestionType switch
        {
            QuestionType.TrueFalseNotGiven when Contradiction().IsMatch(question) && Absence().IsMatch(question) => TfngRules,
            QuestionType.SentenceCompletion when CompletionTarget().IsMatch(question) && CompletionCheck().IsMatch(question) => CompletionRules,
            _ => null,
        };
        if (rules is null)
        {
            return answer;
        }

        var instructionChunks = evidence.Values.Where(span => span.Kind == AssistantEvidenceKind.Instruction)
            .GroupBy(span => span.Candidate.ChunkId);
        foreach (var chunk in instructionChunks)
        {
            var steps = chunk.Select(span => (Span: span, Text: NumberedStep().Replace(span.Text, ""))).ToArray();
            var matches = rules.Select(prefix =>
                steps.FirstOrDefault(step => step.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Span).ToArray();
            if (matches.Any(span => span is null))
            {
                continue;
            }
            var checklist = matches.Select(span => span!.ToCitation()).ToArray();
            if (answer.Citations.Count > 0 && answer.Citations.All(checklist.Contains))
            {
                return AssistantAnswer.FromCitations([checklist[first], .. checklist.Where((_, index) => index != first)]);
            }
        }
        return answer;
    }

    private static AssistantAnswer? PrioritizeWorkedExample(IEnumerable<AssistantEvidenceSpan> evidence,
        AssistantAnswer answer, bool leadWithMissingDetail)
    {
        var solution = evidence.FirstOrDefault(span => span.Kind == AssistantEvidenceKind.WorkedSolution &&
            SolutionContrast().IsMatch(span.Text) && answer.Citations.Contains(span.ToCitation()));
        if (solution is null)
        {
            return null;
        }
        var setup = evidence.Where(span => span.WorkedSolution is { } stored &&
            ReferenceEquals(stored.Candidate, solution.Candidate) && stored.Start == solution.Start &&
            stored.Length == solution.Length).ToArray();
        if (setup is not [var a, var b] || MissingDetail().IsMatch(a.Text) == MissingDetail().IsMatch(b.Text))
        {
            return null;
        }

        var lead = MissingDetail().IsMatch(a.Text) == leadWithMissingDetail ? a.ToCitation() : b.ToCitation();
        var full = solution.ToCitation();
        var redundant = setup.Select(span => span.ToCitation()).Append(full).ToHashSet();
        AssistantCitation[] citations = [lead, full, .. answer.Citations.Where(citation => !redundant.Contains(citation))];
        return citations.Length <= AssistantModelResponse.MaxSegments ? AssistantAnswer.FromCitations(citations) : null;
    }

    [GeneratedRegex(@"^(?:\d+[.)][ \t]+)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedStep();

    [GeneratedRegex(@"\b(?:example|self[- ]check|official|word[- ]limit|option\s+[A-Z])\b|\?\s*\S|\b(?:and|also)\s+(?:what|when|how|why|which|who|whether)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecificOrCompoundRequest();

    [GeneratedRegex(@"\b(?:false|contradict\w*|incompatible|evidence against)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Contradiction();

    [GeneratedRegex(@"\b(?:not given|missing|leaves? open|unreported|not stated|silent)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Absence();

    [GeneratedRegex(@"\b(?:gap|blank|completed sentence)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompletionTarget();

    [GeneratedRegex(@"\b(?:check|verify|make sure|fits?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompletionCheck();

    [GeneratedRegex(@"(?:Answers?|Solutions?):[^\r\n]*\bFalse\b[^\r\n]*\bNot Given\b|(?:Answers?|Solutions?):[^\r\n]*\bNot Given\b[^\r\n]*\bFalse\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SolutionContrast();

    [GeneratedRegex(@"\b(?:did not mention|does not (?:say|state|mention)|no (?:information|data|details?|evidence)|not (?:stated|reported|mentioned|provided))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MissingDetail();
}
