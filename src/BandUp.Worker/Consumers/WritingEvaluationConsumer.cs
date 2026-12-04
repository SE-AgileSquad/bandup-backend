using BandUp.Application.Features.Writing.Evaluation;
using BandUp.Contracts.Messages;
using BandUp.Infrastructure.Messaging;
using BandUp.Worker.Writing;
using Microsoft.Extensions.Logging;

namespace BandUp.Worker.Consumers;

internal sealed class WritingEvaluationConsumer(RabbitMqConnectionProvider connections, RabbitMqTopology topology,
    IWritingEvaluation evaluation, ILogger<WritingEvaluationConsumer> logger)
    : RabbitMqConsumerBase<WritingEvaluationRequestedV1>(connections, topology, null, logger)
{
    protected override string QueueName => MessageRoutes.WritingEvaluationQueue;

    protected override async Task<DeliveryDisposition> HandleDurableAsync(WritingEvaluationRequestedV1 message, CancellationToken ct)
    {
        if (message.SubmissionId == Guid.Empty)
        {
            return DeliveryDisposition.Reject;
        }

        try
        {
            var outcome = await WritingExecutionTelemetry.RunAsync(() => evaluation.EvaluateAsync(message.SubmissionId, ct));
            if (outcome == WritingDeliveryOutcome.Durable)
            {
                return DeliveryDisposition.Acknowledge;
            }
        }
        catch (Exception)
        {
            // Re-evaluate the authoritative state on redelivery, including after an uncertain commit.
        }
        ct.ThrowIfCancellationRequested();
        logger.LogWarning("Writing delivery deferred for redelivery");
        return DeliveryDisposition.Reconnect;
    }
}
