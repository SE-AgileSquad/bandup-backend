using BandUp.Application.Features.Search;
using BandUp.Domain.Content;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Reading;

internal static class ReadingSearchSources
{
    internal static Task<Guid?> ReadUpperBoundAsync(BandUpDbContext context, CancellationToken ct) =>
        context.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM content.passages
            WHERE status = 'Published'
            ORDER BY id DESC LIMIT 1
            """).FirstOrDefaultAsync(ct);

    internal static Task<List<Guid>> ReadPageAsync(BandUpDbContext context, Guid after, Guid upperBound, int limit, CancellationToken ct) =>
        context.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM content.passages
            WHERE status = 'Published' AND id > {after} AND id <= {upperBound}
            ORDER BY id LIMIT {limit}
            """).ToListAsync(ct);

    internal static async Task<SearchSourceSnapshot?> ReadAsync(BandUpDbContext context, SearchSourceKey source,
        CancellationToken cancellationToken)
    {
        var fits = await context.Database.SqlQuery<bool?>($"""
            SELECT octet_length(title)::bigint + octet_length(body) <= {SearchIndexBudget.SourceBytes} AS "Value"
            FROM content.passages WHERE id = {source.Id} AND status = 'Published'
            """).SingleOrDefaultAsync(cancellationToken);
        if (fits is null)
        {
            return null;
        }
        if (!fits.Value)
        {
            throw new SearchIndexBudgetExceededException(nameof(SearchIndexBudget.SourceCharacters));
        }

        // Keep this allowlist independent of admin DTOs and question/answer tables.
        var passage = await context.Passages.AsNoTracking()
            .Where(item => item.Id == source.Id && item.Status == PassageStatus.Published)
            .Select(item => new { item.Version, item.Title, item.Body })
            .SingleOrDefaultAsync(cancellationToken);

        return passage is null ? null : new(source, passage.Version,
            [new(SearchCitationField.Title, passage.Title), new(SearchCitationField.Body, passage.Body)]);
    }

    internal static async Task<bool> LockPublicationAsync(BandUpDbContext context, Guid id, CancellationToken cancellationToken)
    {
        var rows = await context.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM content.passages WHERE id = {id} FOR UPDATE").ToListAsync(cancellationToken);
        return rows.Count != 0;
    }
}
