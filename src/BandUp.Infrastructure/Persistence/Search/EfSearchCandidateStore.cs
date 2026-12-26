using System.Data;
using BandUp.Application.Features.Search;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Search;

internal sealed class EfSearchCandidateStore(BandUpDbContext db, ISearchProcessingAuthority authority, ISearchSourceReader sources)
    : ISearchCandidateStore
{
    public async Task<SearchReadState> ReadStateAsync(Guid caller, CancellationToken ct)
    {
        await using var snapshot = await BeginSnapshotAsync(ct);
        return await CheckStateAsync(caller, ct);
    }

    public async Task<SearchCandidates> FindAsync(Guid caller, ActiveSearchVersion active, string query, float[] vector,
        SearchRetrievalOptions options, CancellationToken ct)
    {
        await using var snapshot = await BeginSnapshotAsync(ct);
        var status = MatchState(await CheckStateAsync(caller, ct), active);
        if (status != SearchRetrievalStatus.Completed)
        {
            return new(status, [], [], 0, 0, 0);
        }

        // Restrict both database rankings to the current learner corpus before applying SQL limits.
        // Fingerprint validation below also catches edits to otherwise published sources.
        var passages = db.Passages.Where(p => p.Status == PassageStatus.Published);
        var lessons = db.Lessons.Where(l => l.Status == LessonStatus.Published);
        var owners = CompatibleOwners(active.Version).Where(owner =>
            (owner.SourceKind == SearchSourceKind.ReadingPassage && passages.Any(p => p.Id == owner.SourceId)) ||
            (owner.SourceKind == SearchSourceKind.Lesson && lessons.Any(l => l.Id == owner.SourceId)));
        var chunks = from chunk in db.Set<SearchChunkRow>().AsNoTracking()
                     join owner in owners on chunk.IndexedSourceId equals owner.Id
                     // A standalone title identifies the source but provides no evidence. Keep it
                     // out of both candidate limits so matching titles cannot crowd out teaching text.
                     where chunk.CitationField != SearchCitationField.Title
                     select chunk;

        var embedding = new Vector(vector);
        var semantic = await chunks.Select(chunk => new
            {
                chunk.Id,
                Score = chunk.Embedding.CosineDistance(embedding)
            }).OrderBy(row => row.Score).ThenBy(row => row.Id)
            .Take(options.SemanticDepth * options.OverfetchFactor).ToListAsync(ct);
        var lexical = await chunks
            .Where(chunk => chunk.SearchText.Matches(EF.Functions.PlainToTsQuery("english", query)))
            .Select(chunk => new
            {
                chunk.Id,
                Score = chunk.SearchText.RankCoverDensity(EF.Functions.PlainToTsQuery("english", query))
            }).OrderByDescending(row => row.Score).ThenBy(row => row.Id)
            .Take(options.LexicalDepth * options.OverfetchFactor).ToListAsync(ct);

        Guid[] ids = semantic.Select(row => row.Id).Concat(lexical.Select(row => row.Id)).Distinct().ToArray();
        var rows = await LoadCandidatesAsync(active.Version, ids, ct);
        var eligible = await CheckPublicationsAsync(rows, ct);
        var valid = rows.Where(row => eligible.Contains(row.ChunkId)).ToDictionary(row => row.ChunkId);
        return new(status,
            semantic.Where(row => valid.ContainsKey(row.Id)).Take(options.SemanticDepth)
                .Select(row => new SearchChannelHit(valid[row.Id], row.Score)).ToArray(),
            lexical.Where(row => valid.ContainsKey(row.Id)).Take(options.LexicalDepth)
                .Select(row => new SearchChannelHit(valid[row.Id], row.Score)).ToArray(),
            semantic.Count, lexical.Count, ids.Length - valid.Count);
    }

    public async Task<SearchValidation> ValidateAsync(Guid caller, ActiveSearchVersion active,
        IReadOnlyList<SearchCandidate> candidates, CancellationToken ct, bool includeLessonBodies = false)
    {
        await using var snapshot = await BeginSnapshotAsync(ct);
        var status = MatchState(await CheckStateAsync(caller, ct), active);
        if (status != SearchRetrievalStatus.Completed)
        {
            return new(status, new HashSet<Guid>());
        }

        var rows = await LoadCandidatesAsync(active.Version, candidates.Select(row => row.ChunkId).ToArray(), ct);
        var byId = rows.ToDictionary(row => row.ChunkId);
        // Full value equality includes the owner UUID, source, revision, fingerprint, processing
        // identity, ordinal, token count, text and locator. A replacement cannot validate an old hit.
        var unchanged = candidates.Where(candidate => byId.GetValueOrDefault(candidate.ChunkId) == candidate);
        if (!includeLessonBodies)
        {
            return new(status, await CheckPublicationsAsync(unchanged, ct));
        }
        var lessonBodies = new Dictionary<Guid, string>();
        return new(status, await CheckPublicationsAsync(unchanged, ct, lessonBodies)) { LessonBodies = lessonBodies };
    }

    private async Task<IDbContextTransaction> BeginSnapshotAsync(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException("Search retrieval requires an independent database snapshot.");
        }
        // Repeatable Read pins the authority, account, index rows and live projections to one snapshot.
        // The caller disposes it before invoking either model.
        return await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
    }

    private async Task<SearchReadState> CheckStateAsync(Guid caller, CancellationToken ct)
    {
        // Both learner modules grant active authenticated users access to the published catalog.
        // Admin privileges do not expand search scope. Keep future source-level ACLs here as well.
        if (caller == Guid.Empty || !await db.Users.AnyAsync(user => user.Id == caller && user.IsActive, ct))
        {
            return new(SearchRetrievalStatus.Unauthorized, null);
        }

        var active = await authority.ReadAsync(ct);
        return new(active is null ? SearchRetrievalStatus.VersionUnavailable : SearchRetrievalStatus.Completed, active);
    }

    private static SearchRetrievalStatus MatchState(SearchReadState state, ActiveSearchVersion active) =>
        state.Status != SearchRetrievalStatus.Completed ? state.Status :
            state.Active == active ? SearchRetrievalStatus.Completed : SearchRetrievalStatus.VersionUnavailable;

    private IQueryable<IndexedSourceRow> CompatibleOwners(SearchIndexVersion version) =>
        db.Set<IndexedSourceRow>().AsNoTracking().Where(owner =>
            owner.Model == version.Model && owner.ModelRevision == version.ModelRevision &&
            owner.EncoderVersion == version.EncoderVersion && owner.ChunkerVersion == version.ChunkerVersion);

    private Task<List<SearchCandidate>> LoadCandidatesAsync(SearchIndexVersion version, Guid[] ids, CancellationToken ct) =>
        ids.Length == 0 ? Task.FromResult(new List<SearchCandidate>()) :
            (from chunk in db.Set<SearchChunkRow>().AsNoTracking()
             join owner in CompatibleOwners(version) on chunk.IndexedSourceId equals owner.Id
             where ids.Contains(chunk.Id)
             select new SearchCandidate(chunk.Id, owner.Id,
                 new SearchChunk(new SearchSourceKey(owner.SourceKind, owner.SourceId), chunk.Ordinal, chunk.Text, chunk.TokenCount,
                     new SearchCitation(chunk.CitationField, chunk.ExampleId, chunk.CitationStart, chunk.CitationLength)),
                 owner.SourceRevision, owner.ContentFingerprint,
                 new SearchIndexVersion(owner.Model, owner.ModelRevision, owner.EncoderVersion, owner.ChunkerVersion)))
            .ToListAsync(ct);

    private async Task<HashSet<Guid>> CheckPublicationsAsync(IEnumerable<SearchCandidate> candidates, CancellationToken ct,
        Dictionary<Guid, string>? lessonBodies = null)
    {
        HashSet<Guid> eligible = [];
        foreach (var group in candidates.GroupBy(item => item.Chunk.Source))
        {
            ct.ThrowIfCancellationRequested();
            SearchSourceSnapshot? source;
            try
            {
                source = await sources.ReadAsync(group.Key, ct);
            }
            catch (SearchIndexBudgetExceededException)
            {
                // Old index rows must not expose a source that is now too large to validate.
                continue;
            }
            if (source is null)
            {
                continue;
            }

            var fingerprint = source.ContentFingerprint;
            foreach (var candidate in group)
            {
                if (candidate.SourceRevision == source.Revision && candidate.ContentFingerprint == fingerprint &&
                    MatchesCitation(source, candidate.Chunk))
                {
                    eligible.Add(candidate.ChunkId);
                    if (lessonBodies is not null && group.Key.Kind == SearchSourceKind.Lesson &&
                        candidate.Chunk.Citation.Field == SearchCitationField.Body && !lessonBodies.ContainsKey(group.Key.Id))
                    {
                        lessonBodies.Add(group.Key.Id, source.Sections.Single(item => item.Field == SearchCitationField.Body).Text);
                    }
                }
            }
        }
        return eligible;
    }

    private static bool MatchesCitation(SearchSourceSnapshot source, SearchChunk chunk)
    {
        var locator = chunk.Citation;
        var section = source.Sections.SingleOrDefault(field => field.Field == locator.Field && field.ExampleId == locator.ExampleId);
        return section is not null && locator.Start >= 0 && locator.Length > 0 &&
            locator.Start <= section.Text.Length - locator.Length &&
            section.Text.AsSpan(locator.Start, locator.Length).SequenceEqual(chunk.Text);
    }
}
