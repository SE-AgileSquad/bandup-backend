using BandUp.Application.Features.Search;
using BandUp.Domain.Learning;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Learning;

internal static class LearningSearchSources
{
    internal static Task<Guid?> ReadUpperBoundAsync(BandUpDbContext context, CancellationToken ct) =>
        context.Database.SqlQuery<Guid?>($"""
            SELECT id AS "Value" FROM learning.lessons
            WHERE status = 'Published'
            ORDER BY id DESC LIMIT 1
            """).FirstOrDefaultAsync(ct);

    internal static Task<List<Guid>> ReadPageAsync(BandUpDbContext context, Guid after, Guid upperBound, int limit, CancellationToken ct) =>
        context.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM learning.lessons
            WHERE status = 'Published' AND id > {after} AND id <= {upperBound}
            ORDER BY id LIMIT {limit}
            """).ToListAsync(ct);

    internal static async Task<SearchSourceSnapshot?> ReadAsync(BandUpDbContext context, SearchSourceKey source,
        CancellationToken cancellationToken)
    {
        // Inspect at most one extra example. Over-budget sources never transfer their text to the worker.
        var budget = await context.Database.SqlQuery<int?>($"""
            SELECT CASE WHEN examples.count > {SearchIndexBudget.Examples} THEN 1
                WHEN octet_length(l.title)::bigint + octet_length(l.body) + examples.bytes > {SearchIndexBudget.SourceBytes}
                THEN 2 ELSE 0 END AS "Value"
            FROM learning.lessons l
            CROSS JOIN LATERAL (
                SELECT count(*) AS count, COALESCE(sum(candidate.bytes), 0) AS bytes
                FROM (
                    SELECT octet_length(e.evidence_sentence)::bigint + octet_length(e.paraphrase) + 1 AS bytes
                    FROM learning.lesson_examples e WHERE e.lesson_id = l.id LIMIT {SearchIndexBudget.Examples + 1}
                ) candidate
            ) examples
            WHERE l.id = {source.Id} AND l.status = 'Published'
            """).SingleOrDefaultAsync(cancellationToken);
        if (budget is null)
        {
            return null;
        }
        if (budget != 0)
        {
            throw new SearchIndexBudgetExceededException(budget == 1
                ? nameof(SearchIndexBudget.Examples) : nameof(SearchIndexBudget.SourceCharacters));
        }

        // A single statement reads the learner-visible lesson and its public worked examples coherently.
        var lesson = await context.Lessons.AsNoTracking().AsSingleQuery()
            .Where(item => item.Id == source.Id && item.Status == LessonStatus.Published)
            .Select(item => new
            {
                item.Title,
                item.Body,
                Examples = item.Examples.OrderBy(example => example.SortOrder).ThenBy(example => example.Id)
                    .Select(example => new { example.Id, example.SortOrder, example.EvidenceSentence, example.Paraphrase })
                    .ToList()
            })
            .SingleOrDefaultAsync(cancellationToken);

        return lesson is null ? null : new(source, null,
            [
                new(SearchCitationField.Title, lesson.Title),
                new(SearchCitationField.Body, lesson.Body),
                ..lesson.Examples.Select(example => new SearchSourceSection(SearchCitationField.Example,
                    example.EvidenceSentence + "\n" + example.Paraphrase, example.Id, example.SortOrder,
                    example.EvidenceSentence.Length))
            ]);
    }

    internal static async Task<bool> LockPublicationAsync(BandUpDbContext context, Guid id, CancellationToken cancellationToken)
    {
        var rows = await context.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM learning.lessons WHERE id = {id} FOR UPDATE").ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return false;
        }

        // The parent lock excludes inserts. Lock all examples of an eligible lesson against child-only edits.
        // If this reaches the extra row, the ensuing budget check rejects the oversized lesson.
        await context.Database.ExecuteSqlAsync(
            $"SELECT id FROM learning.lesson_examples WHERE lesson_id = {id} ORDER BY id LIMIT {SearchIndexBudget.Examples + 1} FOR UPDATE",
            cancellationToken);
        return true;
    }
}
