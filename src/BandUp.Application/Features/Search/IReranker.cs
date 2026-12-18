namespace BandUp.Application.Features.Search;

public readonly record struct QueryDocumentPair(string Query, string Document);

public enum RerankingStatus
{
    Scored,
    Disabled,
    TimedOut,
    InputTooLong,
    Busy
}

/// <summary>Scores are raw relevance logits in input order, with higher scores ranking first.</summary>
/// <remarks>A non-scored status lets retrieval retain its existing ranking. Caller cancellation
/// and model integrity or configuration failures propagate to the caller.</remarks>
public sealed record RerankingResult(RerankingStatus Status, IReadOnlyList<float> Scores)
{
    public InferenceInputLimit? InputLimit { get; init; }
}

public interface IReranker
{
    int CandidateCount { get; }

    /// <summary>Returns a fallback status for overlength inputs, overload, or a deadline.</summary>
    /// <exception cref="InferenceInputLimitException">The candidate batch size is invalid.</exception>
    Task<RerankingResult> ScoreAsync(
        IReadOnlyList<QueryDocumentPair> pairs, CancellationToken cancellationToken = default);
}
