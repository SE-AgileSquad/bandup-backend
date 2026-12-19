namespace BandUp.Application.Features.Search;

/// <summary>Produces unit-normalized embeddings in one fixed model's vector space.</summary>
public interface IEmbeddingModel
{
    int Dimensions { get; }

    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Returns vectors in input order. Inputs exceeding the model limit are rejected.</summary>
    /// <exception cref="InferenceInputLimitException">The request exceeds a text, batch, or token limit.</exception>
    /// <exception cref="InferenceCapacityExceededException">Inference is at capacity. The caller can retry later.</exception>
    Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}
