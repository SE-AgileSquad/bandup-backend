using BandUp.Application.Features.Search;
using BandUp.Infrastructure.AI.Retrieval;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.UnitTests.Features.Search;

public sealed class LocalRetrievalTests
{
    [Fact]
    public async Task DisabledModelsDoNotOpenConfiguredPaths()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AI:Retrieval:Embedding:ArtifactPath"] = "missing-embedding",
            ["AI:Retrieval:Reranking:ArtifactPath"] = "missing-reranker"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLocalRetrievalInference();
        using var provider = services.BuildServiceProvider();

        var embedder = provider.GetRequiredService<IEmbeddingModel>();
        var reranker = provider.GetRequiredService<IReranker>();
        Assert.Equal(384, embedder.Dimensions);
        Assert.Equal(12, reranker.CandidateCount);
        Assert.Equal(1000, new RerankingOptions().TimeoutMilliseconds);
        Assert.Equal(RerankingStatus.Disabled, (await reranker.ScoreAsync([new("A query", "A result")])).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => embedder.EmbedAsync("A query"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reranker.ScoreAsync([new("A query", "A result")], new CancellationToken(canceled: true)));
    }

    [Fact]
    public void EnabledMissingBundleReportsModelAndPath()
    {
        string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var error = Assert.Throws<InvalidDataException>(() =>
            new LocalEmbeddingModel(new EmbeddingOptions { Enabled = true, ArtifactPath = missing }));
        Assert.Contains("sentence-transformers/all-MiniLM-L6-v2", error.Message);
        Assert.Contains(missing, error.Message);
    }

    [Fact]
    public void WordPieceHandlesAccentsPunctuationSpecialsAndEmptyPair()
    {
        var tokenizer = new MiniLmTokenizer(new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["cafe"] = 120, ["!"] = 121, ["re"] = 122, ["##word"] = 123, ["[MASK]"] = 103
        });
        var batch = tokenizer.Encode([new("Café! reword[MASK]", ""), new("", "x")], 0, 2, 10);
        Assert.Equal(new long[] { 101, 120, 121, 122, 123, 103, 102, 102, 101, 102, 100, 102, 0, 0, 0, 0 },
            batch.InputIds);
        Assert.Equal(new long[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0 }, batch.AttentionMask);
        Assert.Equal(new long[] { 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 0, 0 }, batch.TokenTypeIds);
    }

    [Fact]
    public void TokenLimitIncludesBothSeparatorTokens()
    {
        var tokenizer = new MiniLmTokenizer(new Dictionary<string, int> { ["word"] = 110 });
        Assert.Equal(5, tokenizer.Encode([new("word", "word")], 0, 1, 5).Columns);
        var exception = Assert.Throws<InferenceInputLimitException>(() => tokenizer.Encode([new("word", "word")], 0, 1, 4));
        Assert.Equal(InferenceInputLimit.Tokens, exception.Kind);
    }

    [Fact]
    public void OversizedWordProducesOneUnknownAndUsesBoundedStorage()
    {
        var tokenizer = new MiniLmTokenizer(new Dictionary<string, int>());
        ModelInput[] input = [new(new string('x', 16384))];
        tokenizer.Encode(input, 0, 1, 3);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = tokenizer.Encode(input, 0, 1, 3);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(new long[] { 101, 100, 102 }, result.InputIds);
        Assert.InRange(allocated, 0L, 200_000L);
    }

    [Fact]
    public void TokenizationObservesCancellationDuringWordPiece()
    {
        using var source = new CancellationTokenSource();
        var tokenizer = new MiniLmTokenizer(new CancelOnLookup(source));
        Assert.Throws<OperationCanceledException>(() => tokenizer.Encode(
            [new("words second")], 0, 1, 256, source.Token));
    }

    [Fact]
    public void OnlyThePinnedNativeCancellationDiagnosticIsTranslated()
    {
        var token = new CancellationToken(canceled: true);
        const string diagnostic = "[ErrorCode:Fail] Exiting due to terminate flag being set to true.";
        Assert.True(LocalOnnxModel.IsNativeTermination(diagnostic, token));
        Assert.False(LocalOnnxModel.IsNativeTermination(diagnostic, default));
        Assert.False(LocalOnnxModel.IsNativeTermination("[ErrorCode:Fail] Unrelated failure", token));
        Assert.False(LocalOnnxModel.IsNativeTermination(
            "[ErrorCode:InvalidArgument] Exiting due to terminate flag being set to true.", token));
    }

    private sealed class CancelOnLookup(CancellationTokenSource source)
        : Dictionary<string, int>, IReadOnlyDictionary<string, int>
    {
        bool IReadOnlyDictionary<string, int>.TryGetValue(string key, out int value)
        {
            source.Cancel();
            return TryGetValue(key, out value);
        }
    }
}
