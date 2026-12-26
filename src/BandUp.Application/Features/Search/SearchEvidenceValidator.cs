using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Search;

public enum SearchEvidenceStatus { Valid, Stale, Unauthorized, VersionUnavailable, Disabled }

public sealed class SearchEvidenceSelection
{
    internal SearchEvidenceSelection(SearchRetrievalResult retrieval, SearchCandidate[] candidates)
    {
        Retrieval = retrieval;
        Candidates = Array.AsReadOnly(candidates.ToArray());
    }

    internal SearchRetrievalResult Retrieval { get; }
    internal IReadOnlyList<SearchCandidate> Candidates { get; }
}

public interface ISearchEvidenceValidator
{
    /// <summary>Revalidates the whole selection for its original caller and generation without rerunning inference.</summary>
    Task<SearchEvidenceStatus> RevalidateAsync(SearchEvidenceSelection evidence, CancellationToken cancellationToken = default);
}

internal sealed class SearchEvidenceValidator(ICurrentUser currentUser, SearchRetrievalOptions options,
    ISearchCandidateStore store) : ISearchEvidenceValidator
{
    public async Task<SearchEvidenceStatus> RevalidateAsync(SearchEvidenceSelection evidence, CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        ct.ThrowIfCancellationRequested();
        if (evidence.Retrieval.CallerId is not { } caller || caller == Guid.Empty || !IsSameCaller(caller))
        {
            return SearchEvidenceStatus.Unauthorized;
        }
        if (!options.Enabled)
        {
            return SearchEvidenceStatus.Disabled;
        }

        var candidates = evidence.Candidates;
        if (evidence.Retrieval is not { Status: SearchRetrievalStatus.Completed, Generation: { } generation } ||
            candidates.Count is < 1 or > 10 || candidates.Select(candidate => candidate.ChunkId).Distinct().Count() != candidates.Count)
        {
            return SearchEvidenceStatus.Stale;
        }
        var version = candidates[0].Version;
        if (candidates.Any(candidate => candidate.Version != version ||
            !evidence.Retrieval.Hits.Any(hit => hit.Candidate == candidate)))
        {
            return SearchEvidenceStatus.Stale;
        }

        var result = await store.ValidateAsync(caller, new(generation, version), candidates, ct);
        ct.ThrowIfCancellationRequested();
        if (!IsSameCaller(caller))
        {
            return SearchEvidenceStatus.Unauthorized;
        }

        return result.Status switch
        {
            SearchRetrievalStatus.Completed => candidates.All(candidate => result.Eligible.Contains(candidate.ChunkId))
                ? SearchEvidenceStatus.Valid : SearchEvidenceStatus.Stale,
            SearchRetrievalStatus.Unauthorized => SearchEvidenceStatus.Unauthorized,
            SearchRetrievalStatus.VersionUnavailable => SearchEvidenceStatus.VersionUnavailable,
            SearchRetrievalStatus.Disabled => SearchEvidenceStatus.Disabled,
            _ => throw new InvalidOperationException("Unknown search validation status."),
        };
    }

    private bool IsSameCaller(Guid caller) => currentUser.IsAuthenticated && currentUser.UserId == caller;
}
