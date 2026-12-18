using System.Text.Json;
using System.Text.Json.Serialization;
using BandUp.Application.Features.Search;
using BandUp.Infrastructure.AI.Retrieval;
using Microsoft.ML.OnnxRuntime;

namespace BandUp.UnitTests.Features.Search;

[Trait("Category", "LocalOnnxParity")]
public sealed class LocalOnnxParityTests(ITestOutputHelper output)
{
    public static bool ModelDirectoryConfigured => !string.IsNullOrWhiteSpace(ModelDirectory);
    private static string? ModelDirectory => Environment.GetEnvironmentVariable("BANDUP_ONNX_TEST_MODELS");

    [Theory(SkipUnless = nameof(ModelDirectoryConfigured), Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    [InlineData(null)]
    [InlineData("unicode")]
    public async Task EncoderMatchesPythonTokensVectorsAndCosines(string? fixtureCase)
    {
        Golden fixture = ReadGolden("minilm", fixtureCase);
        string directory = Path.Combine(ModelDirectory!, fixture.Model);
        AssertTokens(fixture, directory, ModelSpec.MiniLm);
        using var encoder = new LocalEmbeddingModel(new EmbeddingOptions
        {
            Enabled = true, ArtifactPath = directory, BatchSize = 3
        });

        float[][] vectors = await encoder.EmbedBatchAsync(fixture.Texts);
        AssertClose(fixture.Output, vectors, 3e-5, "embedding");
        var cosines = vectors.Select(left => vectors.Select(right =>
            (float)left.Zip(right, (x, y) => (double)x * y).Sum()).ToArray()).ToArray();
        AssertClose(fixture.Cosines!, cosines, 5e-5, "cosine");
        AssertClose([fixture.Output[0]], [await encoder.EmbedAsync(fixture.Texts[0])], 3e-5, "single embedding");
        var overlength = await Assert.ThrowsAsync<InferenceInputLimitException>(() => encoder.EmbedAsync(Repeat("reading ", 255)));
        Assert.Equal(InferenceInputLimit.Tokens, overlength.Kind);
    }

    [Theory(SkipUnless = nameof(ModelDirectoryConfigured), Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    [InlineData(null)]
    [InlineData("unicode")]
    public async Task RerankerMatchesPythonPairTokensAndLogits(string? fixtureCase)
    {
        Golden fixture = ReadGolden("reranker", fixtureCase);
        string directory = Path.Combine(ModelDirectory!, fixture.Model);
        AssertTokens(fixture, directory, ModelSpec.MiniLmReranker);
        using var reranker = new LocalReranker(new RerankingOptions
        {
            Enabled = true, ArtifactPath = directory, BatchSize = 2, TimeoutMilliseconds = 30000
        });

        var result = await reranker.ScoreAsync(fixture.Texts.Zip(fixture.Pairs!,
            (query, document) => new QueryDocumentPair(query, document)).ToArray());
        Assert.Equal(RerankingStatus.Scored, result.Status);
        AssertClose(fixture.Output, result.Scores.Select(score => new[] { score }).ToArray(), 3e-4, "reranking logit");
        var overlength = await reranker.ScoreAsync([new(Repeat("reading ", 510), "")]);
        Assert.Equal(RerankingStatus.InputTooLong, overlength.Status);
        Assert.Equal(InferenceInputLimit.Tokens, overlength.InputLimit);
    }

    [Fact(SkipUnless = nameof(ModelDirectoryConfigured), Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    public async Task RerankerDeadlineCompletesAndCallerCancellationPropagates()
    {
        using var reranker = new LocalReranker(new RerankingOptions
        {
            Enabled = true, ArtifactPath = Path.Combine(ModelDirectory!, "reranker"),
            BatchSize = 12, TimeoutMilliseconds = 1, MaxBatchCharacters = 65536
        });
        QueryDocumentPair[] pairs = Enumerable.Repeat(
            new QueryDocumentPair("What is the main idea?", Repeat("reading ", 500)), 12).ToArray();
        var first = reranker.ScoreAsync(pairs);
        var queued = reranker.ScoreAsync(pairs);
        Assert.Equal(RerankingStatus.TimedOut, (await first).Status);
        Assert.Equal(RerankingStatus.TimedOut, (await queued).Status);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reranker.ScoreAsync(pairs, new CancellationToken(canceled: true)));
    }

    [Fact(SkipUnless = nameof(ModelDirectoryConfigured), Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    public async Task NativeCancellationPropagatesAndTheSessionCanBeReused()
    {
        using var model = new LocalOnnxModel(ModelSpec.MiniLmReranker, new RerankingOptions
        {
            Enabled = true, ArtifactPath = Path.Combine(ModelDirectory!, "reranker"),
            BatchSize = 12, MaxBatchCharacters = 65536
        });
        var input = new ModelInput("What is the main idea?", Repeat("reading ", 495));
        bool nativeTerminationObserved = false;
        // Require evidence from ONNX itself. Under load an attempt may cancel in managed code.
        foreach (int delay in new[] { 70, 150, 300, 500 })
        {
            using var caller = new CancellationTokenSource();
            var running = model.PredictAsync(12, _ => input, caller.Token);
            caller.CancelAfter(delay);
            try
            {
                await running;
            }
            catch (OperationCanceledException exception)
            {
                Assert.Equal(caller.Token, exception.CancellationToken);
                if (exception.InnerException?.InnerException is OnnxRuntimeException native
                    && LocalOnnxModel.IsNativeTermination(native.Message, caller.Token))
                {
                    nativeTerminationObserved = true;
                    break;
                }
            }
        }

        Assert.True(nativeTerminationObserved, "Expected cancellation to reach an active native call.");
        float[][] scores = await model.PredictAsync(1, _ => new("Question?", "Document."), CancellationToken.None);
        Assert.True(float.IsFinite(Assert.Single(Assert.Single(scores))));
    }

    [Fact(SkipUnless = nameof(ModelDirectoryConfigured), Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    public async Task RawAndBatchLimitsRejectBeforeReadingOrNormalizingTheRest()
    {
        using var model = new LocalOnnxModel(ModelSpec.MiniLm, new EmbeddingOptions
        {
            Enabled = true, ArtifactPath = Path.Combine(ModelDirectory!, "minilm"),
            MaxTextCharacters = 4096, MaxBatchCharacters = 4096, MaxBatchItems = 3
        });
        var batch = await Assert.ThrowsAsync<InferenceInputLimitException>(() =>
            model.PredictAsync(int.MaxValue, _ => throw new InvalidOperationException("Read of oversized batch."), default));
        Assert.Equal(InferenceInputLimit.BatchItems, batch.Kind);
        var oversized = new ModelInput(new string('x', 1_000_000));
        var raw = await Assert.ThrowsAsync<InferenceInputLimitException>(() => model.PredictAsync(2,
            i => i == 0 ? oversized : throw new InvalidOperationException("Read after rejecting raw text."), default));
        Assert.Equal(InferenceInputLimit.TextCharacters, raw.Kind);
        var nearLimit = new ModelInput(new string('x', 3000));
        var aggregate = await Assert.ThrowsAsync<InferenceInputLimitException>(() => model.PredictAsync(3,
            i => i < 2 ? nearLimit : throw new InvalidOperationException("Read after rejecting aggregate size."), default));
        Assert.Equal(InferenceInputLimit.BatchCharacters, aggregate.Kind);
    }

    private static void AssertTokens(Golden fixture, string path, ModelSpec spec)
    {
        Assert.Equal(spec.Revision, fixture.Revision);
        var tokenizer = MiniLmTokenizer.FromVerifiedJson(ModelBundle.Load(path, spec).Tokenizer);
        var inputs = fixture.Texts.Select((text, i) => new ModelInput(text, fixture.Pairs?[i])).ToArray();
        var tokens = tokenizer.Encode(inputs, 0, inputs.Length, spec.TokenLimit);
        Assert.Equal(fixture.Tokens["input_ids"].SelectMany(row => row), tokens.InputIds);
        Assert.Equal(fixture.Tokens["attention_mask"].SelectMany(row => row), tokens.AttentionMask);
        Assert.Equal(fixture.Tokens["token_type_ids"].SelectMany(row => row), tokens.TokenTypeIds);
        if (fixture.Case == "unicode" && fixture.Model == "minilm")
        {
            Assert.Equal(256, tokens.Columns);
            Assert.Equal(256L, fixture.Tokens["attention_mask"][1].Sum());
        }
    }

    private void AssertClose(float[][] expected, float[][] actual, double tolerance, string kind)
    {
        Assert.Equal(expected.Length, actual.Length);
        double largestError = 0;
        for (int row = 0; row < expected.Length; row++)
        {
            Assert.Equal(expected[row].Length, actual[row].Length);
            for (int column = 0; column < expected[row].Length; column++)
            {
                largestError = Math.Max(largestError, Math.Abs((double)expected[row][column] - actual[row][column]));
            }
        }

        output.WriteLine($"{kind}: max absolute error {largestError:G6} (tolerance {tolerance:G6})");
        Assert.InRange(largestError, 0, tolerance);
    }

    private static Golden ReadGolden(string model, string? fixtureCase) =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Features", "Search", "onnx-golden.jsonl"))
            .Select(line => JsonSerializer.Deserialize<Golden>(line)!)
            .Single(fixture => fixture.Model == model && fixture.Case == fixtureCase);

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private sealed record Golden(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("case")] string? Case,
        [property: JsonPropertyName("revision")] string Revision,
        [property: JsonPropertyName("texts")] string[] Texts,
        [property: JsonPropertyName("pairs")] string[]? Pairs,
        [property: JsonPropertyName("tokens")] Dictionary<string, long[][]> Tokens,
        [property: JsonPropertyName("output")] float[][] Output,
        [property: JsonPropertyName("cosines")] float[][]? Cosines);
}
