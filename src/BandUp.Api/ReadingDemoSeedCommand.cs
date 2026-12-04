using BandUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BandUp.Api;

internal static class ReadingDemoSeedCommand
{
    internal static async Task<int> RunAsync(WebApplicationBuilder builder, string[] args)
    {
        try
        {
            bool dryRun = args.Length == 4 && args[3] == "--dry-run";
            if ((args.Length != 3 && !dryRun) || args[0] != "--seed-reading-content" || args[2] != "--local-demo")
            {
                throw new InvalidOperationException("Usage: --seed-reading-content <content.json> --local-demo [--dry-run]");
            }

            string? connection = builder.Configuration.GetConnectionString("Default");
            _ = ReadingDemoSeeder.RequireLocalDemo(builder.Environment.EnvironmentName, optedIn: true, connection);
            string json = await File.ReadAllTextAsync(args[1]);
            var report = await ReadingDemoSeeder.RunAsync(builder.Environment.EnvironmentName,
                optedIn: true, connection, json, dryRun, CancellationToken.None);
            Console.WriteLine(dryRun ? "Dry run. No rows committed." : "Development draft import committed.");
            Console.WriteLine($"Pack inventory: {report.Passages} passages, {report.Questions} questions, " +
                $"{report.Lessons} lessons, {report.Examples} examples, {report.Exercises} exercises, " +
                $"{report.Mappings} mappings. Rows to insert or inserted: {report.NewRows}.");
            Console.WriteLine("New content remains an unreviewed draft. Mappings to draft lessons are inactive.");
            return 0;
        }
        catch (PostgresException exception)
        {
            Console.Error.WriteLine($"Seed stopped. PostgreSQL rejected the transaction ({exception.SqlState}, " +
                $"{exception.ConstraintName ?? "no constraint name"}).");
            return 1;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException pg)
        {
            Console.Error.WriteLine($"Seed stopped. PostgreSQL rejected the transaction ({pg.SqlState}, " +
                $"{pg.ConstraintName ?? "no constraint name"}).");
            return 1;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IOException
            or System.Text.Json.JsonException or BandUp.Domain.Common.DomainException)
        {
            Console.Error.WriteLine($"Seed stopped. {exception.Message}");
            return 1;
        }
        catch (NpgsqlException)
        {
            Console.Error.WriteLine("Seed stopped. Could not complete the PostgreSQL operation.");
            return 1;
        }
    }
}
