using BandUp.Application.Features.Search;
using BandUp.Infrastructure.AI.Retrieval;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.Worker.Search;

internal static class SearchVersionCommand
{
    internal static async Task<int> RunAsync(string[] args)
    {
        bool activate = args[0] == "activate-search-version";
        Guid? expected = null;
        if (activate && (args.Length < 2 || (args[1] != "none" && !TryReadGeneration(args[1], out expected))))
        {
            Console.Error.WriteLine("Usage: activate-search-version <none|expected-generation>");
            return 2;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            using var host = WorkerHost.Build(args[(activate ? 2 : 1)..]);
            await using var scope = host.Services.CreateAsyncScope();
            var authority = scope.ServiceProvider.GetRequiredService<ISearchProcessingAuthority>();
            if (activate)
            {
                host.Services.RequireSearchEncoder();
                var activated = await authority.TryActivateAsync(expected, stop.Token);
                if (activated is null)
                {
                    Console.Error.WriteLine("The expected search processing generation no longer matches.");
                    return 1;
                }
                Console.WriteLine($"Activated {activated.Generation:D} {activated.Version}");
            }
            else
            {
                Console.WriteLine($"Active search version: {await authority.ReadAsync(stop.Token)}");
                Console.WriteLine($"Configured search version: {scope.ServiceProvider.GetRequiredService<ISearchChunker>().Version}");
            }
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static bool TryReadGeneration(string value, out Guid? expected)
    {
        bool valid = Guid.TryParse(value, out Guid generation) && generation != Guid.Empty;
        expected = valid ? generation : null;
        return valid;
    }
}
