using System.Transactions;
using BandUp.Application.Features.Search;
using BandUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.AI.Retrieval;

internal sealed class SearchIndexEncoder(IEmbeddingModel model, ISearchChunker chunker, IOptions<EmbeddingOptions> options,
    BandUpDbContext context) : ISearchIndexEncoder
{
    public SearchIndexVersion Version => ModelSpec.MiniLm.WithChunkerVersion(chunker.Version.ChunkerVersion);
    public int MaxBatchItems => Math.Min(options.Value.MaxBatchItems, options.Value.BatchSize);
    public int MaxTextCharacters => options.Value.MaxTextCharacters;
    public int MaxBatchCharacters => options.Value.MaxBatchCharacters;
    public int MaxTokens => ModelSpec.MiniLm.TokenLimit;
    public int Dimensions => model.Dimensions;

    public Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is not null || Transaction.Current is not null)
        {
            throw new InvalidOperationException("Search embedding must execute outside database transactions.");
        }
        return model.EmbedBatchAsync(texts, cancellationToken);
    }
}
