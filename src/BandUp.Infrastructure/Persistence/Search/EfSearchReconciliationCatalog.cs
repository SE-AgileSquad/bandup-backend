using BandUp.Application.Features.Search;
using BandUp.Infrastructure.Persistence.Queries.Learning;
using BandUp.Infrastructure.Persistence.Queries.Reading;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Search;

internal sealed class EfSearchReconciliationCatalog(BandUpDbContext context) : ISearchReconciliationCatalog
{
    public Task<Guid?> ReadUpperBoundAsync(SearchSourceKind kind, bool indexed, CancellationToken cancellationToken)
    {
        if (!indexed)
        {
            return kind switch
            {
                SearchSourceKind.ReadingPassage => ReadingSearchSources.ReadUpperBoundAsync(context, cancellationToken),
                SearchSourceKind.Lesson => LearningSearchSources.ReadUpperBoundAsync(context, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
        }

        return context.Database.SqlQuery<Guid?>($"""
            SELECT source_id AS "Value" FROM search.indexed_sources
            WHERE source_kind = {kind.ToString()}
            ORDER BY source_id DESC LIMIT 1
            """).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> ReadPageAsync(SearchSourceKind kind, bool indexed, Guid after, Guid upperBound, int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 128);
        if (!indexed)
        {
            return kind switch
            {
                SearchSourceKind.ReadingPassage => await ReadingSearchSources.ReadPageAsync(context, after, upperBound, limit, cancellationToken),
                SearchSourceKind.Lesson => await LearningSearchSources.ReadPageAsync(context, after, upperBound, limit, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
        }

        return await context.Database.SqlQuery<Guid>($"""
            SELECT source_id AS "Value" FROM search.indexed_sources
            WHERE source_kind = {kind.ToString()} AND source_id > {after} AND source_id <= {upperBound}
            ORDER BY source_id LIMIT {limit}
            """).ToListAsync(cancellationToken);
    }
}
