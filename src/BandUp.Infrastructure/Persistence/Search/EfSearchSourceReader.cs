using System.Data;
using BandUp.Application.Features.Search;
using BandUp.Infrastructure.Persistence.Queries.Learning;
using BandUp.Infrastructure.Persistence.Queries.Reading;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Search;

internal sealed class EfSearchSourceReader(BandUpDbContext context) : ISearchSourceReader
{
    public async Task<SearchSourceSnapshot?> ReadAsync(SearchSourceKey source, CancellationToken cancellationToken = default)
    {
        ValidateKey(source);
        if (context.Database.CurrentTransaction is not null)
        {
            return await ReadProjectionAsync();
        }

        // The byte guard and projection must see the same version. Replacement transactions
        // already hold publication locks, and retrieval already has a repeatable-read snapshot.
        await using var snapshot = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        return await ReadProjectionAsync();

        async Task<SearchSourceSnapshot?> ReadProjectionAsync()
        {
            var projection = source.Kind == SearchSourceKind.ReadingPassage
                ? await ReadingSearchSources.ReadAsync(context, source, cancellationToken)
                : await LearningSearchSources.ReadAsync(context, source, cancellationToken);
            if (projection is not null)
            {
                SearchIndexBudget.ValidateSource(projection);
            }
            return projection;
        }
    }

    /// <summary>Acquires the owning module's publication locks in the caller's index transaction.</summary>
    internal Task<bool> LockPublicationAsync(SearchSourceKey source, CancellationToken cancellationToken) =>
        source.Kind == SearchSourceKind.ReadingPassage
            ? ReadingSearchSources.LockPublicationAsync(context, source.Id, cancellationToken)
            : LearningSearchSources.LockPublicationAsync(context, source.Id, cancellationToken);

    internal static void ValidateKey(SearchSourceKey source)
    {
        if (source.Id == Guid.Empty || !Enum.IsDefined(source.Kind))
        {
            throw new ArgumentException("A search source requires a supported kind and a non-empty ID.", nameof(source));
        }
    }
}
