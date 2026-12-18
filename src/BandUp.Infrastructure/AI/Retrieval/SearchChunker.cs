using System.Text.RegularExpressions;
using BandUp.Application.Features.Search;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.AI.Retrieval;

internal sealed partial class SearchChunker : ISearchChunker
{
    internal const int TargetTokens = 180;
    internal const int MaxTokens = 220;
    private const int OverlapTokens = 20;
    private readonly int maxCharacters;
    private readonly Func<string, int, CancellationToken, int?> countTokens;

    public SearchChunker(IOptions<EmbeddingOptions> embedding, IOptions<RerankingOptions> reranking)
        : this(DocumentLimit(embedding.Value, reranking.Value), CreateCounter(embedding.Value))
    {
    }

    internal SearchChunker(int maxCharacters, Func<string, int, CancellationToken, int?> countTokens)
    {
        this.maxCharacters = maxCharacters;
        this.countTokens = countTokens;
        Version = ModelSpec.MiniLm.WithChunkerVersion(FormattableString.Invariant($"structure-v1/{maxCharacters}"));
    }

    public SearchIndexVersion Version { get; }

    public IReadOnlyList<SearchChunk> Chunk(SearchSourceSnapshot source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        SearchIndexBudget.ValidateSource(source);
        List<SearchChunk> chunks = [];
        int remainingCharacters = SearchIndexBudget.ChunkCharacters;
        foreach (var section in source.Sections)
        {
            int start = 0;
            foreach (var match in SectionBreaks().EnumerateMatches(section.Text.AsSpan()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                AppendSection(match.Index);
                start = match.Index + match.Length;
            }
            AppendSection(section.Text.Length);

            void AppendSection(int end) =>
                Append(section, start, end, source.Key, chunks, ref remainingCharacters, cancellationToken);
        }

        return chunks.AsReadOnly();
    }

    private void Append(SearchSourceSection section, int start, int end, SearchSourceKey source,
        List<SearchChunk> chunks, ref int remainingCharacters, CancellationToken cancellationToken)
    {
        string text = section.Text;
        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }
        int next = start;
        while (next < end)
        {
            cancellationToken.ThrowIfCancellationRequested();
            while (next < end && char.IsWhiteSpace(text[next]))
            {
                next++;
            }
            if (next == end)
            {
                break;
            }

            if (chunks.Count == SearchIndexBudget.Chunks)
            {
                throw new SearchIndexBudgetExceededException(nameof(SearchIndexBudget.Chunks));
            }
            int cut = FindCut(text, start, end, cancellationToken);
            if (cut <= next)
            {
                // A short next window can use all of its budget on the previous chunk's overlap.
                start = next;
                cut = FindCut(text, start, end, cancellationToken);
            }

            string value = text[start..cut].Trim();
            SearchIndexBudget.ConsumeChunkCharacters(value.Length, ref remainingCharacters);
            int offset = cut - start - text.AsSpan(start, cut - start).TrimStart().Length;
            int tokens = countTokens(value, MaxTokens, cancellationToken)
                ?? throw new InvalidOperationException("The selected search chunk exceeded its token budget.");
            chunks.Add(new(source, chunks.Count, value, tokens, new(section.Field, section.ExampleId, start + offset, value.Length)));

            next = cut;
            start = next < end ? FindOverlap(text, start, cut, cancellationToken) : end;
        }
    }

    private int FindCut(string text, int start, int end, CancellationToken cancellationToken)
    {
        int ceiling = ScalarBoundary(text, start + Math.Min(end - start, maxCharacters));
        if (ceiling <= start)
        {
            throw new InferenceInputLimitException(InferenceInputLimit.TextCharacters, maxCharacters,
                "The configured document character budget cannot fit the next Unicode scalar.");
        }

        if (ceiling == end && Fits(ceiling, MaxTokens))
        {
            return ceiling;
        }

        int low = start + 1;
        int high = ceiling;
        int best = start;
        while (low <= high)
        {
            int probe = low + (high - low) / 2;
            int boundary = ScalarBoundary(text, probe);
            if (boundary == start || Fits(boundary, TargetTokens))
            {
                best = Math.Max(best, boundary);
                low = probe + 1;
            }
            else
            {
                high = probe - 1;
            }
        }

        if (best == start)
        {
            throw new InvalidOperationException("A single Unicode scalar exceeded the search chunk token budget.");
        }

        // WordPiece counts can change when a word is cut. Every preferred cut is verified directly.
        int floor = start + (best - start) * 2 / 3;
        int wordBoundary = 0;
        for (int cut = best; cut > floor && cut > start; cut--)
        {
            if (cut < end && !char.IsWhiteSpace(text[cut]))
            {
                continue;
            }
            if (text[cut - 1] is '.' or '!' or '?' && Fits(cut, TargetTokens))
            {
                return cut;
            }
            if (wordBoundary == 0 && Fits(cut, TargetTokens))
            {
                wordBoundary = cut;
            }
        }

        return wordBoundary == 0 ? best : wordBoundary;

        bool Fits(int cut, int limit) => countTokens(text[start..cut].Trim(), limit, cancellationToken) is not null;
    }

    private int FindOverlap(string text, int start, int end, CancellationToken cancellationToken)
    {
        // Bound overlap by tokens and raw characters. Never span a paragraph or source field.
        int earliest = Math.Max(start + 1, end - Math.Min(256, maxCharacters / 4));
        int best = end;
        for (int position = end - 1; position >= earliest; position--)
        {
            if (char.IsWhiteSpace(text[position]) || !char.IsWhiteSpace(text[position - 1]))
            {
                continue;
            }
            if (countTokens(text[position..end].TrimEnd(), OverlapTokens + 2, cancellationToken) is null)
            {
                break;
            }
            best = position;
        }
        return best;
    }

    private static int ScalarBoundary(string text, int position) =>
        position < text.Length && position > 0 && char.IsHighSurrogate(text[position - 1])
            && char.IsLowSurrogate(text[position]) ? position - 1 : position;

    private static int DocumentLimit(EmbeddingOptions embedding, RerankingOptions reranking) =>
        Math.Min(Math.Clamp(embedding.MaxTextCharacters, 1, 4096),
            Math.Min(Math.Clamp(reranking.MaxTextCharacters, 1, 4096), Math.Max(1, reranking.MaxBatchCharacters / 2)));

    private static Func<string, int, CancellationToken, int?> CreateCounter(EmbeddingOptions options)
    {
        var tokenizer = new Lazy<MiniLmTokenizer>(() =>
        {
            if (!options.Enabled)
            {
                throw new InvalidOperationException("Enable local embedding to chunk search content.");
            }
            return MiniLmTokenizer.FromVerifiedJson(ModelBundle.LoadPinnedTokenizer(options.ArtifactPath!, ModelSpec.MiniLm));
        });

        return (text, limit, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return tokenizer.Value.Encode([new(text)], 0, 1, limit, cancellationToken).Columns;
            }
            catch (InferenceInputLimitException exception) when (exception.Kind == InferenceInputLimit.Tokens)
            {
                return null;
            }
        };
    }

    [GeneratedRegex(@"\r?\n[^\S\r\n]*\r?\n|(?m)(?=^#{1,6}[ \t])", RegexOptions.CultureInvariant)]
    private static partial Regex SectionBreaks();
}
