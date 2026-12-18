using BandUp.Application.Features.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace BandUp.Worker.Search;

internal enum SearchJobResult { Completed, Obsolete, Retry, Deferred }

/// <summary>Shares one indexing slot between broker delivery and the sweep. Each attempt owns a fresh scope.</summary>
internal sealed class SearchIndexJobRunner(IServiceScopeFactory scopes, IOptions<SearchIndexingOptions> options,
    TimeProvider clock, ILogger<SearchIndexJobRunner> logger) : IDisposable
{
    private readonly SemaphoreSlim slot = new(1, 1);

    public async Task<bool> IsCompatibleAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var active = await services.GetRequiredService<ISearchProcessingAuthority>().ReadAsync(ct);
        return active?.Version == services.GetRequiredService<ISearchChunker>().Version;
    }

    public async Task<SearchJobResult> RunAsync(SearchSourceKey key, string trigger, int attempt, CancellationToken ct)
    {
        await slot.WaitAsync(ct);
        long start = clock.GetTimestamp();
        try
        {
            using var timeout = new CancellationTokenSource(options.Value.AttemptTimeout, clock);
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct);
            await using var scope = scopes.CreateAsyncScope();
            var workflow = scope.ServiceProvider.GetRequiredService<SearchIndexingWorkflow>();
            var outcome = await workflow.ReconcileAsync(key, options.Value.SourceAttempts, operation.Token);
            ct.ThrowIfCancellationRequested();
            logger.LogInformation("Search indexing {Outcome} for {SourceKind}/{SourceId} via {Trigger} in {ElapsedMs} ms (attempt {Attempt})",
                outcome, key.Kind, key.Id, trigger, clock.GetElapsedTime(start).TotalMilliseconds, attempt);
            return outcome switch
            {
                SearchIndexingOutcome.SourceChanging => SearchJobResult.Retry,
                SearchIndexingOutcome.Obsolete => SearchJobResult.Obsolete,
                _ => SearchJobResult.Completed
            };
        }
        catch (SearchIndexBudgetExceededException exception) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Search indexing deferred {SourceKind}/{SourceId} via {Trigger}: exceeded {Limit}",
                key.Kind, key.Id, trigger, exception.Limit);
            return SearchJobResult.Deferred;
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            var result = IsTransient(exception) ? SearchJobResult.Retry : SearchJobResult.Deferred;
            logger.LogWarning("Search indexing {Outcome} for {SourceKind}/{SourceId} via {Trigger} in {ElapsedMs} ms (attempt {Attempt}, {FailureType})",
                result, key.Kind, key.Id, trigger, clock.GetElapsedTime(start).TotalMilliseconds, attempt, exception.GetType().Name);
            return result;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            slot.Release();
        }
    }

    internal static bool IsTransient(Exception exception) => exception switch
    {
        InferenceCapacityExceededException or TimeoutException or OperationCanceledException => true,
        PostgresException { SqlState: "40P01" or "40001" or "55P03" } => true,
        NpgsqlException { IsTransient: true } => true,
        DbUpdateException { InnerException: { } inner } => IsTransient(inner),
        _ => false
    };

    public void Dispose() => slot.Dispose();
}
