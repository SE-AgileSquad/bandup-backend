using BandUp.Infrastructure.AI.Retrieval;
using Microsoft.Extensions.Hosting;

namespace BandUp.Worker.Search;

internal sealed class SearchIndexingStartup(IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        services.RequireSearchEncoder();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
