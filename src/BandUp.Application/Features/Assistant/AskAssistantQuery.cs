using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Search;

namespace BandUp.Application.Features.Assistant;

public sealed record AskAssistantQuery(string Question, long? RequestStartedAt = null) : IQuery<AssistantAnswer>;

public enum AssistantOutcome { Answered, NoAnswer }

public sealed record AssistantCitation(
    SearchSourceKey Source, int? SourceRevision, SearchCitation Location, string Excerpt);

public sealed class AssistantAnswer
{
    private AssistantAnswer(AssistantOutcome outcome, string answer, IReadOnlyList<AssistantCitation> citations)
    {
        Outcome = outcome;
        Answer = answer;
        Citations = citations;
    }

    public AssistantOutcome Outcome { get; }
    public string Answer { get; }
    public IReadOnlyList<AssistantCitation> Citations { get; }

    public static AssistantAnswer NoAnswer() => new(AssistantOutcome.NoAnswer, "I don't have an answer.", []);

    internal static AssistantAnswer FromCitations(IReadOnlyList<AssistantCitation> citations) =>
        new(AssistantOutcome.Answered, string.Join("\n\n", citations.Select(citation => citation.Excerpt)), citations);
}

public static class AssistantErrors
{
    public static Error UnsupportedLanguage() =>
        new("UNSUPPORTED_LANGUAGE", "Send an English-language question.", ErrorType.Validation);

    public static Error Unavailable() =>
        new("ASSISTANT_UNAVAILABLE", "The Assistant is temporarily unavailable.", ErrorType.Unavailable);

    public static Error RetrievalUnavailable() =>
        new("ASSISTANT_RETRIEVAL_UNAVAILABLE", "The Assistant could not obtain supporting content.", ErrorType.Unavailable);

    public static Error ProviderUnavailable() =>
        new("ASSISTANT_PROVIDER_UNAVAILABLE", "The Assistant model is temporarily unavailable.", ErrorType.Unavailable);

    public static Error Timeout() =>
        new("ASSISTANT_TIMEOUT", "The Assistant request timed out.", ErrorType.Unavailable);

    public static Error InvalidResponse() =>
        new("ASSISTANT_INVALID_RESPONSE", "The Assistant could not verify the generated response.", ErrorType.Unavailable);

    public static Error EvidenceChanged() =>
        new("ASSISTANT_EVIDENCE_CHANGED", "The supporting content changed. Try asking again.", ErrorType.Unavailable);
}
