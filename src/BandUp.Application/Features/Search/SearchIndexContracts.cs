using System.Security.Cryptography;
using System.Text.Json;

namespace BandUp.Application.Features.Search;

public enum SearchSourceKind { ReadingPassage, Lesson }

public readonly record struct SearchSourceKey(SearchSourceKind Kind, Guid Id);

public enum SearchCitationField { Title, Body, Example }

/// <summary>Offsets address an exact UTF-16 slice of a canonical source field.</summary>
public sealed record SearchCitation(SearchCitationField Field, Guid? ExampleId, int Start, int Length);

public sealed record SearchSourceSection(SearchCitationField Field, string Text, Guid? ExampleId = null,
    int? ExampleOrder = null, int? ExampleEvidenceLength = null);

/// <summary>A version of an eligible publication. Lessons use fingerprints in place of numbered revisions.</summary>
public sealed class SearchSourceSnapshot
{
    public SearchSourceSnapshot(SearchSourceKey key, int? revision, IEnumerable<SearchSourceSection> sections)
    {
        Key = key;
        Revision = revision;
        Sections = Array.AsReadOnly(sections.ToArray());
    }

    public SearchSourceKey Key { get; }
    public int? Revision { get; }
    public IReadOnlyList<SearchSourceSection> Sections { get; }

    /// <summary>Hashes the exact versioned projection, including section order and citation identity.</summary>
    public string ContentFingerprint => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new { Format = 1, Key, Revision, Sections })));
}

public sealed record SearchIndexVersion(string Model, string ModelRevision, string EncoderVersion, string ChunkerVersion);

public sealed record ActiveSearchVersion(Guid Generation, SearchIndexVersion Version);

public sealed record SearchChunk(SearchSourceKey Source, int Ordinal, string Text, int TokenCount, SearchCitation Citation);

public sealed record EmbeddedSearchChunk(SearchChunk Chunk, ReadOnlyMemory<float> Vector);

public enum SearchIndexState { Ineligible, Missing, Current, Stale, Incompatible }

public enum SearchReplacementResult { Replaced, AlreadyCurrent, SourceChanged, Obsolete }

public enum SearchRemovalResult { RemovedOrAbsent, SourceEligible, Obsolete }

public interface ISearchProcessingAuthority
{
    Task<ActiveSearchVersion?> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Activates this deployment's processing version by comparing the current generation. Null expects no active version.</summary>
    Task<ActiveSearchVersion?> TryActivateAsync(Guid? expectedGeneration, CancellationToken cancellationToken);
}

public interface ISearchReconciliationCatalog
{
    /// <summary>Returns the last key in database order, or null when the stream is empty.</summary>
    Task<Guid?> ReadUpperBoundAsync(SearchSourceKind kind, bool indexed, CancellationToken cancellationToken);

    /// <summary>Returns a keyset page after the cursor and through the inclusive pass boundary.</summary>
    Task<IReadOnlyList<Guid>> ReadPageAsync(SearchSourceKind kind, bool indexed, Guid after, Guid upperBound, int limit,
        CancellationToken cancellationToken);
}

public interface ISearchMutationNotifier
{
    /// <summary>Schedules a source signal in the current transaction's post-commit buffer.</summary>
    void Schedule(SearchSourceKey source);
}

public interface ISearchSourceReader
{
    /// <summary>Reads the current learner-visible projection, or null when the source is ineligible.</summary>
    Task<SearchSourceSnapshot?> ReadAsync(SearchSourceKey source, CancellationToken cancellationToken = default);
}

public interface ISearchChunker
{
    SearchIndexVersion Version { get; }
    IReadOnlyList<SearchChunk> Chunk(SearchSourceSnapshot source, CancellationToken cancellationToken = default);
}

public interface ISearchIndexStore
{
    /// <summary>Compares persisted identity with the current publication and configured processing version.</summary>
    Task<SearchIndexState> GetStateAsync(SearchSourceKey source, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically writes a complete chunk set from a previously read source. Embeddings must be
    /// produced outside the transaction using the reported version. A stale snapshot is rejected.
    /// </summary>
    Task<SearchReplacementResult> ReplaceAsync(SearchSourceSnapshot source, ActiveSearchVersion version,
        IReadOnlyList<EmbeddedSearchChunk> chunks, CancellationToken cancellationToken = default);

    /// <summary>Removes an index only after rechecking eligibility and the active generation under locks.</summary>
    Task<SearchRemovalResult> RemoveIfIneligibleAsync(SearchSourceKey source, ActiveSearchVersion version,
        CancellationToken cancellationToken = default);
}
