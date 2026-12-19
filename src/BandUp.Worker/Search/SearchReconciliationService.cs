using BandUp.Application.Features.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BandUp.Worker.Search;

internal sealed class SearchReconciliationService(IServiceScopeFactory scopes, SearchIndexJobRunner runner,
    IOptions<SearchIndexingOptions> options, TimeProvider clock, ILogger<SearchReconciliationService> logger) : BackgroundService
{
    private sealed class Stream(SearchSourceKind kind, bool indexed)
    {
        public SearchSourceKind Kind { get; } = kind;
        public bool Indexed { get; } = indexed;
        public Guid After { get; set; }
        public Guid? UpperBound { get; set; }
        public Queue<Guid> Pending { get; } = new();
    }

    private readonly Stream[] streams =
    [
        new(SearchSourceKind.ReadingPassage, false), new(SearchSourceKind.Lesson, false),
        new(SearchSourceKind.ReadingPassage, true), new(SearchSourceKind.Lesson, true)
    ];
    private int next;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (await runner.IsCompatibleAsync(stoppingToken))
                    {
                        await RunCycleAsync(stoppingToken);
                    }
                    else
                    {
                        logger.LogWarning("Search reconciliation waiting for a compatible active processing version");
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Search reconciliation cycle deferred ({FailureType})", exception.GetType().Name);
                }
                await Task.Delay(options.Value.Interval, clock, stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping cancels database reads, native inference and the scheduled delay.
        }
    }

    internal async Task RunCycleAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var exhausted = new bool[streams.Length];
        int visited = 0;
        int deferred = 0;
        for (int open = streams.Length; visited < settings.SourcesPerCycle && open > 0;)
        {
            ct.ThrowIfCancellationRequested();
            int current = next;
            next = (next + 1) % streams.Length;
            if (exhausted[current])
            {
                continue;
            }

            var stream = streams[current];
            if (stream.Pending.Count == 0)
            {
                await using var scope = scopes.CreateAsyncScope();
                var catalog = scope.ServiceProvider.GetRequiredService<ISearchReconciliationCatalog>();
                // Keep the database-ordered boundary across cycles so new higher keys cannot extend this pass.
                stream.UpperBound ??= await catalog.ReadUpperBoundAsync(stream.Kind, stream.Indexed, ct);
                if (stream.UpperBound is { } upperBound)
                {
                    foreach (Guid id in await catalog.ReadPageAsync(stream.Kind, stream.Indexed, stream.After,
                        upperBound, settings.PageSize, ct))
                    {
                        stream.Pending.Enqueue(id);
                    }
                }
            }
            if (!stream.Pending.TryDequeue(out Guid source))
            {
                // Start another pass in a later cycle, even if the stream is empty.
                stream.After = Guid.Empty;
                stream.UpperBound = null;
                exhausted[current] = true;
                open--;
                continue;
            }

            stream.After = source;
            visited++;
            var result = await runner.RunAsync(new(stream.Kind, source), "sweep", 1, ct);
            if (result == SearchJobResult.Obsolete)
            {
                break;
            }
            if (result != SearchJobResult.Completed)
            {
                deferred++;
            }
        }
        logger.LogInformation("Search reconciliation visited {Sources} source keys ({Deferred} deferred)", visited, deferred);
    }
}
