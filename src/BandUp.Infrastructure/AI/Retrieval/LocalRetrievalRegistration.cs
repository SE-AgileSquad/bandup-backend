using BandUp.Application.Features.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.AI.Retrieval;

internal class EmbeddingOptions
{
    public bool Enabled { get; set; }
    public string? ArtifactPath { get; set; }
    public int IntraOpThreads { get; set; } = 1;
    public int BatchSize { get; set; } = 8;
    public int MaxConcurrency { get; set; } = 1;
    public int MaxPendingRequests { get; set; } = 2;
    public int MaxTextCharacters { get; set; } = 4096;
    public int MaxBatchCharacters { get; set; } = 32768;
    public int MaxBatchItems { get; set; } = 32;

    internal bool IsValid() => !Enabled ||
        (!string.IsNullOrWhiteSpace(ArtifactPath) && IntraOpThreads is >= 1 and <= 4
            && BatchSize is >= 1 and <= 32 && MaxConcurrency is >= 1 and <= 4
            && MaxPendingRequests is >= 0 and <= 16 && MaxTextCharacters is >= 1 and <= 16384
            && MaxBatchCharacters >= MaxTextCharacters && MaxBatchCharacters <= 131072
            && MaxBatchItems is >= 1 and <= 128);

    internal const string LimitsDescription =
        "Set ArtifactPath, 1–4 IntraOpThreads, 1–32 BatchSize, 1–4 MaxConcurrency, 0–16 MaxPendingRequests, "
        + "1–16384 MaxTextCharacters, MaxBatchCharacters between MaxTextCharacters and 131072, and 1–128 MaxBatchItems.";
}

internal sealed class RerankingOptions : EmbeddingOptions
{
    public int CandidateCount { get; set; } = 12;
    public int TimeoutMilliseconds { get; set; } = 1000;
}

internal static class LocalRetrievalRegistration
{
    internal static void AddLocalRetrievalInference(this IServiceCollection services)
    {
        services.AddOptions<EmbeddingOptions>().BindConfiguration("AI:Retrieval:Embedding")
            .Validate(options => options.IsValid(),
                EmbeddingOptions.LimitsDescription);
        services.AddOptions<RerankingOptions>().BindConfiguration("AI:Retrieval:Reranking")
            .Validate(options => options.IsValid(), EmbeddingOptions.LimitsDescription)
            .Validate(options => !options.Enabled ||
                (options.CandidateCount >= 1 && options.CandidateCount <= options.MaxBatchItems
                    && options.TimeoutMilliseconds is >= 1 and <= 60000),
                "Set CandidateCount between 1 and MaxBatchItems and TimeoutMilliseconds between 1 and 60000.");

        services.AddSingleton<IEmbeddingModel>(provider =>
            new LocalEmbeddingModel(provider.GetRequiredService<IOptions<EmbeddingOptions>>().Value));
        services.AddSingleton<IReranker>(provider =>
            new LocalReranker(provider.GetRequiredService<IOptions<RerankingOptions>>().Value));
        services.AddHostedService<LocalRetrievalStartup>();
    }
}

internal sealed class LocalRetrievalStartup(IServiceProvider services, IOptions<EmbeddingOptions> embedding,
    IOptions<RerankingOptions> reranking, IOptions<SearchRetrievalOptions> search) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (search.Value.Enabled && !embedding.Value.Enabled)
        {
            throw new InvalidOperationException("Set AI:Retrieval:Embedding:Enabled to enable search retrieval.");
        }

        Validate<IEmbeddingModel>(embedding.Value, "Embedding");
        Validate<IReranker>(reranking.Value, "Reranking");
        return Task.CompletedTask;

        void Validate<T>(EmbeddingOptions settings, string feature) where T : notnull
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!settings.Enabled)
            {
                return;
            }

            try
            {
                // Resolve the process singleton once. Requests reuse this verified CPU session.
                _ = services.GetRequiredService<T>();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    $"AI:Retrieval:{feature} could not start with the local bundle at '{settings.ArtifactPath}'.", exception);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
