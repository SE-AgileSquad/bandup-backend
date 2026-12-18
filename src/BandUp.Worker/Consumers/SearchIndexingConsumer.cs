using BandUp.Application.Features.Search;
using BandUp.Contracts.Messages;
using BandUp.Infrastructure.Messaging;
using BandUp.Worker.Search;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BandUp.Worker.Consumers;

internal sealed class SearchIndexingConsumer(RabbitMqConnectionProvider connections, RabbitMqTopology topology,
    SearchIndexJobRunner runner, IOptions<SearchIndexingOptions> options, TimeProvider clock, ILogger<SearchIndexingConsumer> logger)
    : RabbitMqConsumerBase<SearchSourceChangedV1>(connections, topology, null, logger)
{
    protected override string QueueName => MessageRoutes.SearchIndexingQueue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await base.ExecuteAsync(stoppingToken);
                return;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Search consumer unavailable ({FailureType}); the database sweep will continue",
                    exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken);
            }
        }
    }

    protected override async Task WaitUntilReadyAsync(CancellationToken stoppingToken)
    {
        while (!await runner.IsCompatibleAsync(stoppingToken))
        {
            logger.LogWarning("Search consumer waiting for a compatible active processing version");
            await Task.Delay(TimeSpan.FromSeconds(15), clock, stoppingToken);
        }
    }

    protected override async Task<DeliveryDisposition> HandleDurableAsync(SearchSourceChangedV1 message, CancellationToken ct)
    {
        SearchSourceKind? kind = message.Kind switch
        {
            nameof(SearchSourceKind.Lesson) => SearchSourceKind.Lesson,
            nameof(SearchSourceKind.ReadingPassage) => SearchSourceKind.ReadingPassage,
            _ => null
        };
        if (kind is null || message.SourceId == Guid.Empty)
        {
            logger.LogWarning("Rejected search notification with invalid source identity");
            return DeliveryDisposition.Reject;
        }

        int attempts = options.Value.DeliveryAttempts;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            var outcome = await runner.RunAsync(new(kind.Value, message.SourceId), "rabbitmq", attempt, ct);
            if (outcome == SearchJobResult.Obsolete)
            {
                return DeliveryDisposition.Reconnect;
            }
            if (outcome != SearchJobResult.Retry)
            {
                return DeliveryDisposition.Acknowledge;
            }
            if (attempt < attempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), clock, ct);
            }
        }

        // Every unfinished key is recoverable from the published owner or its persisted index.
        // The sweep is independent of broker availability and revisits both sets.
        logger.LogWarning("Search notification handed to reconciliation after {Attempts} attempts for {SourceKind}/{SourceId}",
            attempts, kind.Value, message.SourceId);
        return DeliveryDisposition.Acknowledge;
    }
}
