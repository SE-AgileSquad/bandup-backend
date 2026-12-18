namespace BandUp.Application.Features.Search;

public sealed class SearchIndexBudgetExceededException(string limit)
    : Exception($"Search source exceeds the {limit} indexing limit.")
{
    public string Limit { get; } = limit;
}

internal static class SearchIndexBudget
{
    internal const int SourceCharacters = 32_768;
    internal const int Examples = 32;
    internal const int Chunks = 128;
    internal const int ChunkCharacters = 65_536;

    // UTF-8 needs at most three bytes per UTF-16 code unit. The database guard
    // bounds transfer size, and the managed guard below enforces the exact limit.
    internal const int SourceBytes = SourceCharacters * 3;

    internal static void ValidateSource(SearchSourceSnapshot source)
    {
        int remaining = SourceCharacters;
        int examples = 0;
        foreach (var section in source.Sections)
        {
            if (section.Field == SearchCitationField.Example && ++examples > Examples)
            {
                throw new SearchIndexBudgetExceededException(nameof(Examples));
            }
            if (section.Text.Length > remaining)
            {
                throw new SearchIndexBudgetExceededException(nameof(SourceCharacters));
            }
            remaining -= section.Text.Length;
        }
    }

    internal static void ValidateChunks(IReadOnlyList<SearchChunk> chunks)
    {
        if (chunks.Count > Chunks)
        {
            throw new SearchIndexBudgetExceededException(nameof(Chunks));
        }
        int remaining = ChunkCharacters;
        foreach (var chunk in chunks)
        {
            ConsumeChunkCharacters(chunk.Text.Length, ref remaining);
        }
    }

    internal static void ConsumeChunkCharacters(int length, ref int remaining)
    {
        if (length > remaining)
        {
            throw new SearchIndexBudgetExceededException(nameof(ChunkCharacters));
        }
        remaining -= length;
    }
}
