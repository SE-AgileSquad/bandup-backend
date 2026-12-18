namespace BandUp.Application.Features.Search;

public interface ISearchIndexEncoder
{
    SearchIndexVersion Version { get; }
    int MaxBatchItems { get; }
    int MaxTextCharacters { get; }
    int MaxBatchCharacters { get; }
    int MaxTokens { get; }
    int Dimensions { get; }

    /// <summary>Returns one vector per requested text in input order.</summary>
    Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken);
}

public enum SearchIndexingOutcome { Indexed, AlreadyCurrent, RemovedOrAbsent, Obsolete, SourceChanging }

/// <summary>Reconciles a source identity with live publication state. Call directly, outside the command pipeline.</summary>
public sealed class SearchIndexingWorkflow(ISearchSourceReader sources, ISearchIndexStore store,
    ISearchProcessingAuthority authority, ISearchChunker chunker, ISearchIndexEncoder encoder)
{
    public async Task<SearchIndexingOutcome> ReconcileAsync(SearchSourceKey key, int sourceAttempts, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var active = await authority.ReadAsync(ct);
        if (active is null || active.Version != chunker.Version || active.Version != encoder.Version)
        {
            return SearchIndexingOutcome.Obsolete;
        }

        for (int attempt = 0; attempt < sourceAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var source = await sources.ReadAsync(key, ct);
            if (source is null)
            {
                var removed = await store.RemoveIfIneligibleAsync(key, active, ct);
                if (removed != SearchRemovalResult.SourceEligible)
                {
                    return removed == SearchRemovalResult.Obsolete
                        ? SearchIndexingOutcome.Obsolete : SearchIndexingOutcome.RemovedOrAbsent;
                }
                continue;
            }

            SearchIndexBudget.ValidateSource(source);
            var state = await store.GetStateAsync(key, ct);
            if (state == SearchIndexState.Current)
            {
                return SearchIndexingOutcome.AlreadyCurrent;
            }
            if (state == SearchIndexState.Ineligible)
            {
                continue;
            }

            var embedded = await EmbedAsync(source, ct);
            var result = await store.ReplaceAsync(source, active, embedded, ct);
            switch (result)
            {
                case SearchReplacementResult.Replaced: return SearchIndexingOutcome.Indexed;
                case SearchReplacementResult.AlreadyCurrent: return SearchIndexingOutcome.AlreadyCurrent;
                case SearchReplacementResult.Obsolete: return SearchIndexingOutcome.Obsolete;
            }
        }
        return SearchIndexingOutcome.SourceChanging;
    }

    private async Task<EmbeddedSearchChunk[]> EmbedAsync(SearchSourceSnapshot source, CancellationToken ct)
    {
        var chunks = chunker.Chunk(source, ct);
        SearchIndexBudget.ValidateChunks(chunks);
        var embedded = new EmbeddedSearchChunk[chunks.Count];
        int batchItems = Math.Min(8, encoder.MaxBatchItems);
        if (batchItems < 1)
        {
            throw new InvalidOperationException("The indexing encoder has no usable batch capacity.");
        }

        for (int offset = 0; offset < chunks.Count;)
        {
            ct.ThrowIfCancellationRequested();
            var texts = new List<string>(batchItems);
            int remainingCharacters = encoder.MaxBatchCharacters;
            while (texts.Count < batchItems && offset + texts.Count < chunks.Count)
            {
                int ordinal = offset + texts.Count;
                var chunk = chunks[ordinal];
                if (chunk.Ordinal != ordinal || chunk.Source != source.Key ||
                    chunk.TokenCount > encoder.MaxTokens || chunk.Text.Length > encoder.MaxTextCharacters ||
                    chunk.Text.Length > encoder.MaxBatchCharacters)
                {
                    throw new ArgumentException("The canonical chunk exceeds encoder limits or has invalid ownership.");
                }
                if (chunk.Text.Length > remainingCharacters)
                {
                    break;
                }
                remainingCharacters -= chunk.Text.Length;
                texts.Add(chunk.Text);
            }

            var vectors = await encoder.EmbedBatchAsync(texts, ct);
            if (vectors.Length != texts.Count)
            {
                throw new InvalidDataException("The indexing encoder returned the wrong number of vectors.");
            }

            // The encoder contract is positional. Keep each result with the exact canonical input at that offset.
            for (int i = 0; i < vectors.Length; i++)
            {
                var vector = vectors[i];
                if (vector.Length != encoder.Dimensions || vector.Any(value => !float.IsFinite(value)) ||
                    vector.All(value => value == 0))
                {
                    throw new InvalidDataException("The indexing encoder returned an invalid vector.");
                }
                embedded[offset + i] = new(chunks[offset + i], vector);
            }
            offset += texts.Count;
        }

        return embedded;
    }
}
