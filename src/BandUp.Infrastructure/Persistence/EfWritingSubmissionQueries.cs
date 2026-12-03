using BandUp.Application.Common;
using BandUp.Application.Features.Writing;
using BandUp.Domain.Writing;
using BandUp.Infrastructure.Persistence.Configurations.Writing;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal sealed class EfWritingSubmissionQueries(BandUpDbContext context) : IWritingSubmissionQueries
{
    private IQueryable<WritingSubmission> Owned(Guid owner) =>
        context.WritingSubmissions.AsNoTracking().Where(s => s.UserId == owner);

    public Task<bool> HasSubmissionsAsync(Guid owner, DateTimeOffset now, CancellationToken ct) =>
        Owned(owner).AnyAsync(submission => submission.SubmittedAt <= now, ct);

    public async Task<WritingDashboardSnapshot?> FindDashboardSnapshotAsync(
        Guid owner, DateTimeOffset cutoff, CancellationToken ct)
    {
        // Select both submissions in one snapshot. Extract only numeric scores from the feedback document.
        var row = await context.Database.SqlQuery<DashboardRow>($"""
            WITH latest AS (
                SELECT id, prompt_id, prompt_title, submitted_at, started_at, completed_at, status
                FROM writing.writing_submissions
                WHERE user_id = {owner} AND submitted_at <= {cutoff}
                ORDER BY submitted_at DESC, id DESC
                LIMIT 1
            ), successful AS (
                SELECT id, prompt_id, prompt_title, completed_at
                FROM writing.writing_submissions
                WHERE user_id = {owner} AND submitted_at <= {cutoff}
                    AND status = 'Succeeded' AND completed_at <= {cutoff}
                ORDER BY submitted_at DESC, id DESC
                LIMIT 1
            )
            SELECT l.id AS "Id", l.prompt_id AS "PromptId", l.prompt_title AS "Title",
                l.submitted_at AS "SubmittedAt",
                CASE WHEN l.completed_at <= {cutoff} THEN l.completed_at END AS "CompletedAt",
                CASE WHEN l.completed_at <= {cutoff} THEN l.status
                    WHEN l.started_at <= {cutoff} THEN 'Processing' ELSE 'Queued' END AS "Status",
                s.id AS "SuccessId", s.prompt_id AS "SuccessPromptId", s.prompt_title AS "SuccessTitle",
                s.completed_at AS "SuccessCompletedAt", f.estimated_overall_band AS "Overall",
                jsonb_extract_path_text(f.payload, 'criteria', 'tr', 'score')::numeric AS "Tr",
                jsonb_extract_path_text(f.payload, 'criteria', 'cc', 'score')::numeric AS "Cc",
                jsonb_extract_path_text(f.payload, 'criteria', 'lr', 'score')::numeric AS "Lr",
                jsonb_extract_path_text(f.payload, 'criteria', 'gra', 'score')::numeric AS "Gra"
            FROM latest l LEFT JOIN successful s ON TRUE
            LEFT JOIN writing.writing_feedbacks f ON f.submission_id = s.id
            """).SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var latest = new WritingDashboardSubmission(row.Id, row.PromptId, row.Title,
            Enum.Parse<WritingEvaluationStatus>(row.Status), row.SubmittedAt, row.CompletedAt);
        if (row.SuccessId is not { } successId)
        {
            return new(latest, null);
        }
        if (row is not { SuccessPromptId: { } promptId, SuccessTitle: { } title, SuccessCompletedAt: { } completed,
            Overall: { } overall, Tr: { } tr, Cc: { } cc, Lr: { } lr, Gra: { } gra }
            || !BandScores.IsValid(overall) || !BandScores.IsValid(tr) || !BandScores.IsValid(cc)
            || !BandScores.IsValid(lr) || !BandScores.IsValid(gra))
        {
            throw new InvalidOperationException("A successful Writing submission has incomplete dashboard scores.");
        }
        return new(latest, new(successId, promptId, title, completed, overall, tr, cc, lr, gra));
    }

    private sealed record DashboardRow(Guid Id, Guid PromptId, string Title, DateTimeOffset SubmittedAt,
        DateTimeOffset? CompletedAt, string Status, Guid? SuccessId, Guid? SuccessPromptId, string? SuccessTitle,
        DateTimeOffset? SuccessCompletedAt, decimal? Overall, decimal? Tr, decimal? Cc, decimal? Lr, decimal? Gra);

    public async Task<PagedResult<WritingSubmissionHistoryItemDto>> ListAsync(Guid owner, PageRequest page, CancellationToken ct)
    {
        var owned = Owned(owner);
        int total = await owned.CountAsync(ct);
        // Skip takes an int. Compare the wide offset with the row count before narrowing it.
        long offset = ((long)page.Page - 1) * page.PageSize;
        if (offset >= total)
        {
            return PagedResult<WritingSubmissionHistoryItemDto>.Create([], page, total);
        }

        var items = await owned.OrderByDescending(s => s.SubmittedAt).ThenByDescending(s => s.Id)
            .Skip((int)offset).Take(page.PageSize)
            .Select(s => new WritingSubmissionHistoryItemDto(s.Id, s.PromptId, EF.Property<string>(s, "PromptTitle"),
                s.Status, s.SubmittedAt, s.CompletedAt, s.Status == WritingEvaluationStatus.Succeeded
                    ? context.WritingFeedbacks.AsNoTracking().Where(f => f.Id == s.Id)
                        .Select(f => (decimal?)f.EstimatedOverallBand).FirstOrDefault()
                    : null))
            .ToListAsync(ct);
        if (items.Any(item => item.Status == WritingEvaluationStatus.Succeeded && item.EstimatedOverallBand is null))
        {
            throw new InvalidOperationException("A successful Writing submission is missing its feedback.");
        }
        return PagedResult<WritingSubmissionHistoryItemDto>.Create(items, page, total);
    }

    public Task<WritingEvaluationStatusDto?> FindStatusAsync(Guid owner, Guid id, CancellationToken ct) =>
        Owned(owner).Where(s => s.Id == id)
            .Select(s => new WritingEvaluationStatusDto(s.Id, s.Status, s.SubmittedAt, s.CompletedAt, null, null))
            .SingleOrDefaultAsync(ct);

    public Task<WritingSubmissionDetailDto?> FindDetailAsync(Guid owner, Guid id, CancellationToken ct) =>
        Owned(owner).Where(s => s.Id == id)
            .Select(s => new WritingSubmissionDetailDto(s.Id, s.EssayText,
                new WritingPromptDto(s.PromptId, EF.Property<string>(s, "PromptTitle"), EF.Property<string>(s, "PromptText"))))
            .SingleOrDefaultAsync(ct);

    public async Task<WritingFeedbackDto?> FindSuccessfulFeedbackAsync(Guid owner, Guid id, CancellationToken ct)
    {
        var content = await (
            from submission in Owned(owner)
            where submission.Id == id && submission.Status == WritingEvaluationStatus.Succeeded
            join feedback in context.WritingFeedbacks.AsNoTracking() on submission.Id equals feedback.Id
            select feedback.Content).SingleOrDefaultAsync(ct);
        return content is null ? null : WritingFeedbackConfiguration.ToPublicFeedback(content);
    }
}
