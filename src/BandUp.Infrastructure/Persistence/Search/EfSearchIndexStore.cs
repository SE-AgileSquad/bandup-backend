using System.Data;
using BandUp.Application.Features.Search;
using BandUp.Infrastructure.AI.Retrieval;
using Microsoft.EntityFrameworkCore;
using Pgvector;

namespace BandUp.Infrastructure.Persistence.Search;

internal sealed class EfSearchIndexStore(DbContextOptions<BandUpDbContext> options, ISearchChunker chunker, TimeProvider clock)
    : ISearchIndexStore
{
    public async Task<SearchIndexState> GetStateAsync(SearchSourceKey source, CancellationToken cancellationToken = default)
    {
        EfSearchSourceReader.ValidateKey(source);
        await using var context = new BandUpDbContext(options, clock);
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var live = await new EfSearchSourceReader(context).ReadAsync(source, cancellationToken);
        if (live is null)
        {
            return SearchIndexState.Ineligible;
        }

        var indexed = await ForSource(context, source).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return indexed switch
        {
            null => SearchIndexState.Missing,
            _ when indexed.Version != chunker.Version => SearchIndexState.Incompatible,
            _ when Matches(indexed, live.Revision, live.ContentFingerprint) => SearchIndexState.Current,
            _ => SearchIndexState.Stale
        };
    }

    public async Task<SearchReplacementResult> ReplaceAsync(SearchSourceSnapshot source, ActiveSearchVersion active,
        IReadOnlyList<EmbeddedSearchChunk> chunks, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(chunks);
        EfSearchSourceReader.ValidateKey(source.Key);
        var version = active.Version;
        if (version != chunker.Version)
        {
            return SearchReplacementResult.Obsolete;
        }

        // Validate provenance, complete coverage and vectors before taking database locks.
        SearchIndexBudget.ValidateSource(source);
        string fingerprint = source.ContentFingerprint;
        Guid indexId = Guid.CreateVersion7();
        SearchChunkRow[] rows = PrepareChunks(source, chunks, indexId, cancellationToken);

        await using var context = new BandUpDbContext(options, clock);
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (!await EfSearchProcessingAuthority.IsActiveAndLockAsync(context, active, cancellationToken))
        {
            return SearchReplacementResult.Obsolete;
        }
        await LockIndexAsync(context, source.Key, cancellationToken);
        var publication = new EfSearchSourceReader(context);
        if (!await publication.LockPublicationAsync(source.Key, cancellationToken))
        {
            return SearchReplacementResult.SourceChanged;
        }

        var live = await publication.ReadAsync(source.Key, cancellationToken);
        if (live is null || live.Revision != source.Revision || live.ContentFingerprint != fingerprint)
        {
            return SearchReplacementResult.SourceChanged;
        }

        var indexed = await ForSource(context, source.Key).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (indexed is not null && Matches(indexed, source.Revision, fingerprint) && indexed.Version == version)
        {
            return SearchReplacementResult.AlreadyCurrent;
        }

        await ForSource(context, source.Key).ExecuteDeleteAsync(cancellationToken);
        context.Add(new IndexedSourceRow
        {
            Id = indexId,
            SourceKind = source.Key.Kind,
            SourceId = source.Key.Id,
            SourceRevision = source.Revision,
            ContentFingerprint = fingerprint,
            Model = version.Model,
            ModelRevision = version.ModelRevision,
            EncoderVersion = version.EncoderVersion,
            ChunkerVersion = version.ChunkerVersion,
            IndexedAt = clock.GetUtcNow()
        });
        context.AddRange(rows);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return SearchReplacementResult.Replaced;
    }

    public async Task<SearchRemovalResult> RemoveIfIneligibleAsync(SearchSourceKey source, ActiveSearchVersion active,
        CancellationToken cancellationToken = default)
    {
        EfSearchSourceReader.ValidateKey(source);
        await using var context = new BandUpDbContext(options, clock);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        if (active.Version != chunker.Version ||
            !await EfSearchProcessingAuthority.IsActiveAndLockAsync(context, active, cancellationToken))
        {
            return SearchRemovalResult.Obsolete;
        }
        await LockIndexAsync(context, source, cancellationToken);
        var publication = new EfSearchSourceReader(context);
        await publication.LockPublicationAsync(source, cancellationToken);
        // Always reread after locking. A delayed cleanup for a draft must leave its published index alone.
        if (await publication.ReadAsync(source, cancellationToken) is not null)
        {
            return SearchRemovalResult.SourceEligible;
        }
        await ForSource(context, source).ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return SearchRemovalResult.RemovedOrAbsent;
    }

    private SearchChunkRow[] PrepareChunks(SearchSourceSnapshot source, IReadOnlyList<EmbeddedSearchChunk> chunks,
        Guid indexId, CancellationToken cancellationToken)
    {
        var canonical = chunker.Chunk(source, cancellationToken);
        if (chunks.Count != canonical.Count)
        {
            throw new ArgumentException("Supply embeddings for the complete canonical chunk set.", nameof(chunks));
        }

        var rows = new SearchChunkRow[canonical.Count];
        for (int i = 0; i < rows.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = canonical[i];
            var candidate = chunks[i];
            if (candidate.Chunk != chunk || chunk.Source != source.Key || chunk.Ordinal != i)
            {
                throw new ArgumentException("Chunk text, order, and citation must match the canonical source.", nameof(chunks));
            }

            if (candidate.Vector.Length != ModelSpec.MiniLm.Dimensions)
            {
                throw new ArgumentException("MiniLM requires a 384-dimensional embedding.", nameof(chunks));
            }
            float[] vector = candidate.Vector.ToArray();
            if (vector.Any(value => !float.IsFinite(value)) || vector.All(value => value == 0))
            {
                throw new ArgumentException("A cosine embedding must be finite and nonzero.", nameof(chunks));
            }

            rows[i] = new()
            {
                Id = Guid.CreateVersion7(),
                IndexedSourceId = indexId,
                Ordinal = i,
                Text = chunk.Text,
                Embedding = new(vector),
                TokenCount = chunk.TokenCount,
                CitationField = chunk.Citation.Field,
                ExampleId = chunk.Citation.ExampleId,
                CitationStart = chunk.Citation.Start,
                CitationLength = chunk.Citation.Length
            };
        }
        return rows;
    }

    private static IQueryable<IndexedSourceRow> ForSource(BandUpDbContext context, SearchSourceKey source) =>
        context.Set<IndexedSourceRow>().Where(row => row.SourceKind == source.Kind && row.SourceId == source.Id);

    private static bool Matches(IndexedSourceRow row, int? revision, string fingerprint) =>
        row.SourceRevision == revision && row.ContentFingerprint == fingerprint;

    // The transaction advisory lock serializes replace and remove, including the first write.
    // Hash collisions can serialize unrelated keys without making their rows interchangeable.
    private static Task LockIndexAsync(BandUpDbContext context, SearchSourceKey source, CancellationToken cancellationToken)
    {
        string key = $"bandup-search/{source.Kind}/{source.Id:D}";
        return context.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }
}
