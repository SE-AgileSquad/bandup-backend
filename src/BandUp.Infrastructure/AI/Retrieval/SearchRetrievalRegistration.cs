using BandUp.Application.Features.Search;
using BandUp.Infrastructure.Persistence;
using BandUp.Infrastructure.Persistence.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.AI.Retrieval;

internal static class SearchRetrievalRegistration
{
    internal static void AddSearchRetrieval(this IServiceCollection services)
    {
        services.AddOptions<SearchRetrievalOptions>().BindConfiguration(SearchRetrievalOptions.Section)
            .Validate(options => options.IsValid(), "Search retrieval settings are out of range.").ValidateOnStart();
        services.AddScoped(provider => provider.GetRequiredService<IOptions<SearchRetrievalOptions>>().Value);
        services.AddSingleton<SearchQueryTokenizer>();
        services.AddScoped<ISearchQueryEncoder, SearchQueryEncoder>();
        services.AddScoped<ISearchCandidateReranker, SearchCandidateReranker>();
        services.AddScoped<ISearchCandidateStore, EfSearchCandidateStore>();
        services.AddScoped<ISearchRetrieval, SearchRetrieval>();
        services.AddScoped<ISearchEvidenceValidator, SearchEvidenceValidator>();
    }

    internal static void RequireNoTransaction(BandUpDbContext db)
    {
        if (db.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException("Search inference must execute outside database transactions.");
        }
    }
}

internal sealed class SearchQueryTokenizer(IOptions<EmbeddingOptions> options)
{
    private readonly Lazy<MiniLmTokenizer> tokenizer = new(() =>
    {
        if (!options.Value.Enabled)
        {
            throw new InvalidOperationException("Enable the local embedding model before enabling search retrieval.");
        }
        return MiniLmTokenizer.FromVerifiedJson(ModelBundle.LoadPinnedTokenizer(options.Value.ArtifactPath!, ModelSpec.MiniLm));
    });

    internal int Count(string text, int limit, CancellationToken ct) =>
        tokenizer.Value.Encode([new ModelInput(text)], 0, 1, limit, ct).Columns;
}

internal sealed class SearchQueryEncoder(ISearchChunker chunker, SearchQueryTokenizer tokenizer,
    IServiceProvider services, BandUpDbContext db) : ISearchQueryEncoder
{
    public SearchIndexVersion Version => ModelSpec.MiniLm.WithChunkerVersion(chunker.Version.ChunkerVersion);

    public void Validate(string query, int maxTokens, CancellationToken ct)
    {
        // The encoder counts both special tokens. Some Unicode inputs normalize to no tokens.
        if (tokenizer.Count(query, maxTokens, ct) <= 2)
        {
            throw new ArgumentException("The search query has no searchable tokens.", nameof(query));
        }
    }

    public Task<float[]> EmbedAsync(string query, CancellationToken ct)
    {
        SearchRetrievalRegistration.RequireNoTransaction(db);
        return services.GetRequiredService<IEmbeddingModel>().EmbedAsync(query, ct);
    }
}

internal sealed class SearchCandidateReranker(IOptions<RerankingOptions> options, TimeProvider clock,
    IServiceProvider services, BandUpDbContext db) : ISearchCandidateReranker
{
    public int CandidateCount => options.Value.Enabled ? options.Value.CandidateCount : 0;

    public async Task<RerankingResult> ScoreAsync(IReadOnlyList<QueryDocumentPair> pairs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return new(RerankingStatus.Disabled, []);
        }
        SearchRetrievalRegistration.RequireNoTransaction(db);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(settings.TimeoutMilliseconds), clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct);
        var scores = new float[pairs.Count];
        int maxItems = Math.Min(settings.BatchSize, Math.Min(settings.MaxBatchItems, settings.CandidateCount));
        try
        {
            // Validate every pair's character budget before invoking the model. Repeated query
            // text counts once per pair. The existing model enforces the actual pair token limit.
            foreach (var pair in pairs)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (pair.Query.Length > settings.MaxTextCharacters || pair.Document.Length > settings.MaxTextCharacters)
                {
                    return TooLong(InferenceInputLimit.TextCharacters);
                }
                if (pair.Query.Length + pair.Document.Length > settings.MaxBatchCharacters)
                {
                    return TooLong(InferenceInputLimit.BatchCharacters);
                }
            }

            var model = services.GetRequiredService<IReranker>();
            for (int offset = 0; offset < pairs.Count;)
            {
                deadline.Token.ThrowIfCancellationRequested();
                int remaining = settings.MaxBatchCharacters;
                List<QueryDocumentPair> batch = new(maxItems);
                while (batch.Count < maxItems && offset + batch.Count < pairs.Count)
                {
                    var pair = pairs[offset + batch.Count];
                    int characters = pair.Query.Length + pair.Document.Length;
                    if (characters > remaining)
                    {
                        break;
                    }
                    batch.Add(pair);
                    remaining -= characters;
                }

                var result = await model.ScoreAsync(batch, deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                if (result.Status != RerankingStatus.Scored)
                {
                    return new(result.Status, []) { InputLimit = result.InputLimit };
                }
                if (result.Scores.Count != batch.Count || result.Scores.Any(logit => !float.IsFinite(logit)))
                {
                    throw new InvalidDataException("The search reranker returned invalid batch scores.");
                }
                for (int i = 0; i < batch.Count; i++)
                {
                    scores[offset + i] = result.Scores[i];
                }
                offset += batch.Count;
            }
            deadline.Token.ThrowIfCancellationRequested();
            return new(RerankingStatus.Scored, scores);
        }
        catch (OperationCanceledException exception) when (exception.CancellationToken == deadline.Token && timeout.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            return new(RerankingStatus.TimedOut, []);
        }

        RerankingResult TooLong(InferenceInputLimit limit)
        {
            ct.ThrowIfCancellationRequested();
            return new(timeout.IsCancellationRequested ? RerankingStatus.TimedOut : RerankingStatus.InputTooLong, [])
                { InputLimit = timeout.IsCancellationRequested ? null : limit };
        }
    }
}
