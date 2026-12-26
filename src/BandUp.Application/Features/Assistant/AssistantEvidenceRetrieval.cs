using System.Collections.ObjectModel;
using System.Globalization;
using BandUp.Application.Common;
using BandUp.Application.Features.Search;

namespace BandUp.Application.Features.Assistant;

public sealed class AssistantEvidenceResult
{
    internal AssistantEvidenceResult(string originalQuestion, SearchRetrievalResult retrieval, SearchCandidate[] candidates,
        bool rewriteUsed, bool originalFallbackUsed)
    {
        OriginalQuestion = originalQuestion;
        RewriteUsed = rewriteUsed;
        OriginalFallbackUsed = originalFallbackUsed;
        RetrievedHits = retrieval.Hits;
        Selection = candidates.Length == 0 ? null : new SearchEvidenceSelection(retrieval, candidates);
        Candidates = new ReadOnlyDictionary<string, SearchCandidate>(candidates
            .Select((candidate, index) => (Id: "e" + (index + 1).ToString(CultureInfo.InvariantCulture), Candidate: candidate))
            .ToDictionary(item => item.Id, item => item.Candidate, StringComparer.Ordinal));
        Spans = AssistantEvidenceSpans.Create(Candidates, retrieval.LessonBodies);
    }

    public string OriginalQuestion { get; }
    public SearchEvidenceSelection? Selection { get; }
    public IReadOnlyDictionary<string, SearchCandidate> Candidates { get; }
    internal IReadOnlyDictionary<string, AssistantEvidenceSpan> Spans { get; }
    internal bool RewriteUsed { get; }
    internal bool OriginalFallbackUsed { get; }
    internal IReadOnlyList<SearchHit> RetrievedHits { get; }
}

public sealed class AssistantEvidenceRetrieval(ISearchRetrieval search)
{
    internal const int TopK = 5;
    internal const int MaxEvidenceCharacters = 8192;

    /// <summary>Prepares candidate evidence for later answerability assessment.</summary>
    public async Task<Result<AssistantEvidenceResult>> PrepareAsync(string? question, CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        ct.ThrowIfCancellationRequested();
        if (AssistantQuestion.Validate(question) is { } validationError)
        {
            return Result<AssistantEvidenceResult>.Failure(validationError);
        }

        string original = question!;
        string query = AssistantQuestion.Rewrite(original);
        bool rewriteUsed = query != original;
        while (true)
        {
            bool rewritten = query != original;
            SearchRetrievalResult result;
            try
            {
                result = await search.RetrieveAsync(query, TopK, ct);
                ct.ThrowIfCancellationRequested();
            }
            catch (InferenceCapacityExceededException)
            {
                ct.ThrowIfCancellationRequested();
                return Result<AssistantEvidenceResult>.Failure(AssistantErrors.RetrievalUnavailable());
            }
            catch (ArgumentException error) when (error.ParamName == "query" ||
                error is InferenceInputLimitException { Kind: InferenceInputLimit.Tokens or InferenceInputLimit.TextCharacters })
            {
                ct.ThrowIfCancellationRequested();
                if (rewritten)
                {
                    query = original;
                    continue;
                }
                return Result<AssistantEvidenceResult>.Failure(AssistantQuestion.Invalid(
                    "Enter a question with searchable text within the configured search limits."));
            }

            switch (result.Status)
            {
                case SearchRetrievalStatus.Unauthorized:
                    return Result<AssistantEvidenceResult>.Failure(Error.Unauthorized("Sign in to ask the Assistant."));
                case SearchRetrievalStatus.Disabled:
                case SearchRetrievalStatus.VersionUnavailable:
                    return Result<AssistantEvidenceResult>.Failure(AssistantErrors.RetrievalUnavailable());
                case SearchRetrievalStatus.Completed:
                    var candidates = Select(result.Hits);
                    var evidence = new AssistantEvidenceResult(original, result, candidates, rewriteUsed, rewriteUsed && !rewritten);
                    ct.ThrowIfCancellationRequested();
                    if (rewritten && (evidence.Spans.Count == 0 ||
                        !AssistantQuestion.HasTopicOverlap(query, candidates.Select(candidate => candidate.Chunk.Text))))
                    {
                        query = original;
                        continue;
                    }
                    return Result<AssistantEvidenceResult>.Success(evidence);
                default:
                    throw new InvalidOperationException("Unknown search retrieval status.");
            }
        }
    }

    internal static SearchCandidate[] Select(IReadOnlyList<SearchHit> hits)
    {
        var selected = new List<SearchCandidate>(TopK);
        int remaining = MaxEvidenceCharacters;
        foreach (var hit in hits.Take(TopK))
        {
            var candidate = hit.Candidate;
            var chunk = candidate.Chunk;
            if (chunk.Citation.Field == SearchCitationField.Title || chunk.Citation.Start < 0 ||
                chunk.Citation.Length != chunk.Text.Length || string.IsNullOrWhiteSpace(chunk.Text) ||
                selected.Any(other => other.ChunkId == candidate.ChunkId || Contains(other, candidate)))
            {
                continue;
            }

            var contained = selected.Where(other => Contains(candidate, other)).ToArray();
            int additional = chunk.Text.Length - contained.Sum(other => other.Chunk.Text.Length);
            if (additional > remaining)
            {
                continue;
            }

            selected.RemoveAll(contained.Contains);
            selected.Add(candidate);
            remaining -= additional;
        }
        return selected.ToArray();
    }

    private static bool Contains(SearchCandidate outer, SearchCandidate inner)
    {
        var left = outer.Chunk.Citation;
        var right = inner.Chunk.Citation;
        return outer.Chunk.Source == inner.Chunk.Source && outer.SourceRevision == inner.SourceRevision &&
            outer.ContentFingerprint == inner.ContentFingerprint && left.Field == right.Field &&
            left.ExampleId == right.ExampleId && left.Start <= right.Start &&
            left.Start + (long)left.Length >= right.Start + (long)right.Length;
    }
}
