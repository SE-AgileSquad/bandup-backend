using BandUp.Application.Features.Writing.Evaluation;
using BandUp.Application.Features.Writing.Finalization;
using BandUp.Application.Features.Writing.Publishing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BandUp.Worker.Writing;

internal sealed class WritingProcessingRecoveryService(IServiceScopeFactory scopes, IWritingEvaluation evaluation,
    WritingProcessingOptions options, IOptions<WritingPublishingOptions> publishingOptions, TimeProvider clock,
    ILogger<WritingProcessingRecoveryService> logger) : BackgroundService
{
    private readonly Dictionary<Guid, Task> _attempts = [];
    private WritingProcessingRecoveryCandidate? _cursor;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int batchSize = publishingOptions.Value.ExpirationBatchSize;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                foreach (var id in _attempts.Where(entry => entry.Value.IsCompleted).Select(entry => entry.Key).ToArray())
                {
                    await _attempts[id];
                    _attempts.Remove(id);
                }

                await RecoverBatchAsync(batchSize, stoppingToken);
                await Task.Delay(options.RecoveryPollInterval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            await Task.WhenAll(_attempts.Values);
        }
    }

    private async Task RecoverBatchAsync(int batchSize, CancellationToken ct)
    {
        IReadOnlyList<WritingProcessingRecoveryCandidate> candidates;
        try
        {
            candidates = await WritingExecutionTelemetry.RunAsync(async () =>
            {
                await using var scope = scopes.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<IWritingProcessingRecoveryScan>()
                    .ReadDueAsync(_cursor, batchSize, ct);
            });
        }
        catch (Exception)
        {
            ct.ThrowIfCancellationRequested();
            logger.LogWarning("Writing processing recovery scan deferred");
            return;
        }

        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            _cursor = candidate;
            try
            {
                var available = await WritingExecutionTelemetry.RunAsync(() =>
                    evaluation.RecoverOrCheckAttemptAsync(candidate.SubmissionId, ct));
                if (available && _attempts.Count < options.Concurrency && !_attempts.ContainsKey(candidate.SubmissionId))
                {
                    // Bound the tracked attempts, including waiters, and keep scanning for terminal settlements.
                    _attempts.Add(candidate.SubmissionId, EvaluateAsync(candidate.SubmissionId, ct));
                }
            }
            catch (Exception)
            {
                ct.ThrowIfCancellationRequested();
                logger.LogWarning("Writing processing recovery candidate deferred");
            }
        }
        if (candidates.Count < batchSize)
        {
            _cursor = null;
        }
    }

    private async Task EvaluateAsync(Guid id, CancellationToken ct)
    {
        try
        {
            var outcome = await WritingExecutionTelemetry.RunAsync(() => evaluation.EvaluateAsync(id, ct));
            if (outcome == WritingDeliveryOutcome.Deferred && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Writing recovery attempt deferred");
            }
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            logger.LogWarning("Writing recovery attempt deferred");
        }
    }
}
