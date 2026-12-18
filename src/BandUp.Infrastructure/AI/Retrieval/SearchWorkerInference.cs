using BandUp.Application.Features.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.AI.Retrieval;

public static class SearchWorkerInference
{
    public static void DisableWorkerReranking(this IServiceCollection services) =>
        services.PostConfigure<RerankingOptions>(options => options.Enabled = false);

    public static IEmbeddingModel RequireSearchEncoder(this IServiceProvider services)
    {
        if (!services.GetRequiredService<IOptions<EmbeddingOptions>>().Value.Enabled)
        {
            throw new InvalidOperationException("Set AI:Retrieval:Embedding:Enabled to enable search indexing.");
        }
        // Resolving the model verifies the local bundle and constructs the CPU session.
        return services.GetRequiredService<IEmbeddingModel>();
    }
}
