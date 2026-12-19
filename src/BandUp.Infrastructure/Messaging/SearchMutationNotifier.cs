using BandUp.Application.Abstractions;
using BandUp.Application.Features.Search;
using BandUp.Contracts.Messages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.Messaging;

internal sealed class SearchMutationNotifier(IMessageBuffer buffer, IDirectMessagePublisher publisher,
    IOptions<SearchIndexingOptions> options, TimeProvider clock, ILogger<SearchMutationNotifier> logger) : ISearchMutationNotifier
{
    public void Schedule(SearchSourceKey source)
    {
        if (options.Value.PublishNotifications && buffer.IsOpen && publisher is not InMemoryMessagePublisher)
        {
            buffer.Enqueue(ct => PublishAsync(source, ct));
        }
    }

    private async Task PublishAsync(SearchSourceKey source, CancellationToken ct)
    {
        try
        {
            using var timeout = new CancellationTokenSource(options.Value.PublishTimeout, clock);
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct);
            await publisher.PublishAsync(new SearchSourceChangedV1(source.Kind.ToString(), source.Id), operation.Token);
        }
        catch (Exception exception)
        {
            // This signal follows a committed mutation. The database sweep recovers missing or uncertain publishes.
            logger.LogWarning("Search notification deferred to reconciliation for {SourceKind}/{SourceId} ({FailureType})",
                source.Kind, source.Id, exception.GetType().Name);
        }
    }
}
