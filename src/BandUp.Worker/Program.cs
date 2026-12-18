using BandUp.Worker.Search;
using Microsoft.Extensions.Hosting;

namespace BandUp.Worker;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() is "search-version" or "activate-search-version")
        {
            return await SearchVersionCommand.RunAsync(args);
        }
        await WorkerHost.Build(args).RunAsync();
        return 0;
    }
}
