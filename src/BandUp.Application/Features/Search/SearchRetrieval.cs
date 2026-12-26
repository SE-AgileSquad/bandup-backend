using BandUp.Application.Abstractions;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

namespace BandUp.Application.Features.Search;

/// <summary>Retrieves English educational material using the host's trusted current caller.</summary>
/// <remarks>Input contains only the query and Top-K. Call outside command transactions.</remarks>
public interface ISearchRetrieval
{
    Task<SearchRetrievalResult> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default);
}

public enum SearchRetrievalStatus { Completed, Disabled, Unauthorized, VersionUnavailable }

/// <summary>Identifies the exact stored chunk and the publication and processing identity it was built from.</summary>
public sealed record SearchCandidate(Guid ChunkId, Guid IndexedSourceId, SearchChunk Chunk, int? SourceRevision,
    string ContentFingerprint, SearchIndexVersion Version);

public sealed record SearchHit(SearchCandidate Candidate, double FusionScore, int? SemanticRank,
    double? CosineDistance, int? LexicalRank, double? LexicalScore, float? RerankerLogit = null);

/// <summary>A completed result reflects the final validation snapshot and includes its processing generation.</summary>
public sealed record SearchRetrievalResult(SearchRetrievalStatus Status, Guid? Generation,
    IReadOnlyList<SearchHit> Hits, RerankingStatus? Reranking)
{
    internal Guid? CallerId { get; init; }
    // Used only in-process to interpret lesson-body offsets from the same validated snapshot.
    internal IReadOnlyDictionary<Guid, string> LessonBodies { get; init; } = ReadOnlyDictionary<Guid, string>.Empty;
}

internal sealed class SearchRetrievalOptions
{
    public const string Section = "AI:Retrieval:Search";
    public bool Enabled { get; set; }
    public int MaxQueryCharacters { get; set; } = 1024;
    public int MaxQueryTokens { get; set; } = 220;
    public int SemanticDepth { get; set; } = 20;
    public int LexicalDepth { get; set; } = 20;
    public int OverfetchFactor { get; set; } = 3;
    public int RrfK { get; set; } = 60;

    internal bool IsValid() => MaxQueryCharacters is >= 1 and <= 1024 && MaxQueryTokens is >= 3 and <= 220
        && SemanticDepth is >= 1 and <= 50 && LexicalDepth is >= 1 and <= 50
        && OverfetchFactor is >= 1 and <= 4 && RrfK is >= 1 and <= 1000;
}

internal sealed record SearchChannelHit(SearchCandidate Candidate, double Score);
internal sealed record SearchReadState(SearchRetrievalStatus Status, ActiveSearchVersion? Active);
internal sealed record SearchCandidates(SearchRetrievalStatus Status, IReadOnlyList<SearchChannelHit> Semantic,
    IReadOnlyList<SearchChannelHit> Lexical, int SemanticFetched, int LexicalFetched, int Rejected);
internal sealed record SearchValidation(SearchRetrievalStatus Status, IReadOnlySet<Guid> Eligible)
{
    internal IReadOnlyDictionary<Guid, string> LessonBodies { get; init; } = ReadOnlyDictionary<Guid, string>.Empty;
}

internal interface ISearchCandidateStore
{
    Task<SearchReadState> ReadStateAsync(Guid caller, CancellationToken ct);

    /// <summary>Ranks and validates candidates within one snapshot before their text leaves the store.</summary>
    Task<SearchCandidates> FindAsync(Guid caller, ActiveSearchVersion active, string query, float[] vector,
        SearchRetrievalOptions options, CancellationToken ct);

    /// <summary>Revalidates the original candidate identities against a fresh coherent snapshot.</summary>
    Task<SearchValidation> ValidateAsync(Guid caller, ActiveSearchVersion active,
        IReadOnlyList<SearchCandidate> candidates, CancellationToken ct, bool includeLessonBodies = false);
}

internal interface ISearchQueryEncoder
{
    SearchIndexVersion Version { get; }
    void Validate(string query, int maxTokens, CancellationToken ct);
    Task<float[]> EmbedAsync(string query, CancellationToken ct);
}

internal interface ISearchCandidateReranker
{
    int CandidateCount { get; }
    Task<RerankingResult> ScoreAsync(IReadOnlyList<QueryDocumentPair> pairs, CancellationToken ct);
}

internal sealed class SearchRetrieval(ICurrentUser currentUser, SearchRetrievalOptions options, ISearchCandidateStore store,
    ISearchQueryEncoder encoder, ISearchCandidateReranker reranker, TimeProvider clock, ILogger<SearchRetrieval> logger)
    : ISearchRetrieval
{
    public async Task<SearchRetrievalResult> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(topK, 10);
        ArgumentNullException.ThrowIfNull(query);
        if (query.Length > options.MaxQueryCharacters)
        {
            throw new InferenceInputLimitException(InferenceInputLimit.TextCharacters, options.MaxQueryCharacters,
                "The search query exceeds the character limit.");
        }
        ValidateText(query);

        long start = clock.GetTimestamp();
        SearchCandidates? candidates = null;
        RerankingStatus? reranking = null;
        int finalRejected = 0;
        try
        {
            if (!options.Enabled)
            {
                return Empty(SearchRetrievalStatus.Disabled);
            }
            if (!currentUser.IsAuthenticated || currentUser.UserId is not { } caller || caller == Guid.Empty)
            {
                return Empty(SearchRetrievalStatus.Unauthorized);
            }

            var state = await store.ReadStateAsync(caller, ct);
            if (state.Status != SearchRetrievalStatus.Completed)
            {
                return Empty(state.Status);
            }
            if (state.Active is not { } active || active.Version != encoder.Version)
            {
                return Empty(SearchRetrievalStatus.VersionUnavailable);
            }

            encoder.Validate(query, options.MaxQueryTokens, ct);
            var vector = await encoder.EmbedAsync(query, ct);
            if (vector.Length != 384 || vector.Any(value => !float.IsFinite(value)) ||
                vector.Sum(value => (double)value * value) is < 0.99 or > 1.01)
            {
                throw new InvalidDataException("Search requires a finite, unit-normalized 384-dimensional query embedding.");
            }

            candidates = await store.FindAsync(caller, active, query, vector, options, ct);
            if (candidates.Status != SearchRetrievalStatus.Completed)
            {
                return Empty(candidates.Status);
            }

            if (!IsSameCaller(caller))
            {
                return Empty(SearchRetrievalStatus.Unauthorized);
            }

            var ranked = Fuse(candidates.Semantic, candidates.Lexical, options.RrfK);
            int count = Math.Min(reranker.CandidateCount, ranked.Length);
            if (count > 0)
            {
                var pairs = ranked.Take(count).Select(hit => new QueryDocumentPair(query, hit.Candidate.Chunk.Text)).ToArray();
                var result = await reranker.ScoreAsync(pairs, ct);
                ct.ThrowIfCancellationRequested();
                reranking = result.Status;
                if (result.Status == RerankingStatus.Scored)
                {
                    if (result.Scores.Count != count || result.Scores.Any(logit => !float.IsFinite(logit)))
                    {
                        throw new InvalidDataException("The search reranker returned invalid scores.");
                    }
                    // Sort only the scored prefix. Stable ordering preserves hybrid rank on equal logits.
                    ranked = ranked.Take(count).Select((hit, rank) => hit with { RerankerLogit = result.Scores[rank] })
                        .OrderByDescending(hit => hit.RerankerLogit).Concat(ranked.Skip(count)).ToArray();
                }
            }
            else if (reranker.CandidateCount == 0)
            {
                reranking = RerankingStatus.Disabled;
            }

            if (!IsSameCaller(caller))
            {
                return Empty(SearchRetrievalStatus.Unauthorized);
            }
            var final = await store.ValidateAsync(caller, active, ranked.Select(hit => hit.Candidate).ToArray(), ct, includeLessonBodies: true);
            ct.ThrowIfCancellationRequested();
            if (final.Status != SearchRetrievalStatus.Completed)
            {
                return Empty(final.Status);
            }

            finalRejected = ranked.Length - final.Eligible.Count;
            var hits = ranked.Where(hit => final.Eligible.Contains(hit.Candidate.ChunkId)).Take(topK).ToArray();
            var lessonBodies = hits.Select(hit => hit.Candidate.Chunk.Source.Id).Distinct()
                .Where(final.LessonBodies.ContainsKey).ToDictionary(id => id, id => final.LessonBodies[id]);
            return new(SearchRetrievalStatus.Completed, active.Generation, hits, reranking)
            {
                CallerId = caller,
                LessonBodies = lessonBodies,
            };
        }
        finally
        {
            logger.LogInformation("Search retrieval took {ElapsedMs} ms. Semantic {Semantic}, lexical {Lexical}, rejected before reranking {Rejected}, rejected after reranking {FinalRejected}, reranking {Reranking}",
                clock.GetElapsedTime(start).TotalMilliseconds, candidates?.SemanticFetched ?? 0,
                candidates?.LexicalFetched ?? 0, candidates?.Rejected ?? 0, finalRejected, reranking);
        }
    }

    private bool IsSameCaller(Guid caller) => currentUser.IsAuthenticated && currentUser.UserId == caller;

    private static SearchRetrievalResult Empty(SearchRetrievalStatus status) => new(status, null, [], null);

    private static void ValidateText(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("Enter a search query.", nameof(query));
        }
        for (int i = 0; i < query.Length; i++)
        {
            char c = query[i];
            if (char.IsHighSurrogate(c) && i + 1 < query.Length && char.IsLowSurrogate(query[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(c) || (char.IsControl(c) && !char.IsWhiteSpace(c)))
            {
                throw new ArgumentException("The search query contains invalid characters.", nameof(query));
            }
        }
    }

    /// <summary>Fuses one-based channel ranks without comparing the underlying score scales.</summary>
    internal static SearchHit[] Fuse(IReadOnlyList<SearchChannelHit> semantic, IReadOnlyList<SearchChannelHit> lexical, int k)
    {
        var fused = new Dictionary<Guid, SearchHit>();
        Add(semantic, semanticChannel: true);
        Add(lexical, semanticChannel: false);
        return fused.Values.OrderByDescending(hit => hit.FusionScore)
            .ThenBy(hit => hit.Candidate.ChunkId).ToArray();

        void Add(IReadOnlyList<SearchChannelHit> channel, bool semanticChannel)
        {
            var seen = new HashSet<Guid>();
            foreach (var hit in channel)
            {
                Guid id = hit.Candidate.ChunkId;
                if (!seen.Add(id))
                {
                    continue;
                }

                int rank = seen.Count;
                double contribution = 1d / (k + rank);
                var existing = fused.GetValueOrDefault(id) ?? new SearchHit(hit.Candidate, 0, null, null, null, null);
                fused[id] = semanticChannel
                    ? existing with { FusionScore = existing.FusionScore + contribution, SemanticRank = rank, CosineDistance = hit.Score }
                    : existing with { FusionScore = existing.FusionScore + contribution, LexicalRank = rank, LexicalScore = hit.Score };
            }
        }
    }
}
