using BandUp.Application.Features.Search;

namespace BandUp.Infrastructure.AI.Retrieval;

internal sealed class LocalEmbeddingModel(EmbeddingOptions options) : IEmbeddingModel, IDisposable
{
    private readonly LocalOnnxModel? model = options.Enabled ? new(ModelSpec.MiniLm, options) : null;

    public int Dimensions => ModelSpec.MiniLm.Dimensions;

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        var vectors = await EmbedBatchAsync([text], cancellationToken).ConfigureAwait(false);
        return vectors[0];
    }

    public Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(texts);
        var encoder = model ?? throw new InvalidOperationException("Local retrieval embedding is disabled.");
        return encoder.PredictAsync(texts.Count, i => new ModelInput(texts[i]), cancellationToken);
    }

    public void Dispose() => model?.Dispose();
}

internal sealed class LocalReranker(RerankingOptions options) : IReranker, IDisposable
{
    private readonly LocalOnnxModel? model = options.Enabled ? new(ModelSpec.MiniLmReranker, options) : null;
    private readonly TimeSpan timeout = TimeSpan.FromMilliseconds(options.TimeoutMilliseconds);

    public int CandidateCount { get; } = options.CandidateCount;

    public async Task<RerankingResult> ScoreAsync(
        IReadOnlyList<QueryDocumentPair> pairs, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(pairs);
        if (model is null)
        {
            return new(RerankingStatus.Disabled, []);
        }

        int count = pairs.Count;
        LocalOnnxModel.ValidateBatchCount(count, CandidateCount);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            var scores = await model.PredictAsync(count, i =>
            {
                QueryDocumentPair pair = pairs[i];
                return new ModelInput(pair.Query ?? throw new ArgumentException("Query is required.", nameof(pairs)),
                    pair.Document ?? throw new ArgumentException("Document is required.", nameof(pairs)));
            }, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return new(RerankingStatus.Scored, scores.Select(row => row[0]).ToArray());
        }
        catch (OperationCanceledException exception) when (exception.CancellationToken == deadline.Token
            && deadline.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(RerankingStatus.TimedOut, []);
        }
        catch (InferenceInputLimitException exception) when (exception.Kind != InferenceInputLimit.BatchItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(RerankingStatus.InputTooLong, []) { InputLimit = exception.Kind };
        }
        catch (InferenceCapacityExceededException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(RerankingStatus.Busy, []);
        }
    }

    public void Dispose() => model?.Dispose();
}
