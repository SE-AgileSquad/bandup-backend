using BandUp.Application.Features.Exams;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Exams;

internal sealed class ExamDashboardQueries(BandUpDbContext context) : IExamDashboardQueries
{
    private IQueryable<Attempt> Submitted(Guid owner, DateTimeOffset cutoff) =>
        context.Attempts.AsNoTracking().Where(attempt => attempt.UserId == owner
            && attempt.Status == AttemptStatus.Submitted && attempt.StartedAt <= cutoff && attempt.SubmittedAt <= cutoff);

    public async Task<ExamDashboardTrendDto> GetTrendAsync(
        Guid owner, IReadOnlyList<ExamDashboardWeek> weeks, DateTimeOffset cutoff, CancellationToken ct)
    {
        if (weeks.Count == 0)
        {
            throw new ArgumentException("At least one calendar week is required.", nameof(weeks));
        }
        DateOnly[] dates = [.. weeks.Select(week => week.WeekStart)];
        DateTimeOffset[] starts = [.. weeks.Select(week => week.StartInclusive)];
        DateTimeOffset[] ends = [.. weeks.Select(week => week.EndExclusive)];
        // A lateral top-one lookup per supplied window keeps the result bounded, even with many retakes.
        List<TrendRow> rows = await context.Database.SqlQuery<TrendRow>($"""
            WITH current_band AS (
                SELECT id, submitted_at, approx_band FROM exams.attempts
                WHERE user_id = {owner} AND status = 'Submitted' AND started_at <= {cutoff}
                    AND submitted_at <= {cutoff} AND approx_band IS NOT NULL
                ORDER BY submitted_at DESC, id DESC LIMIT 1
            )
            SELECT w.week_start AS "WeekStart", latest.id AS "AttemptId", latest.approx_band AS "EstimatedBand",
                current_band.id AS "LatestAttemptId", current_band.submitted_at AS "LatestSubmittedAt",
                current_band.approx_band AS "LatestEstimatedBand"
            FROM unnest({dates}::date[], {starts}::timestamptz[], {ends}::timestamptz[])
                AS w(week_start, start_at, end_at)
            LEFT JOIN current_band ON TRUE
            LEFT JOIN LATERAL (
                SELECT a.id, a.approx_band
                FROM exams.attempts a
                WHERE a.user_id = {owner} AND a.status = 'Submitted' AND a.started_at <= {cutoff}
                    AND a.submitted_at >= w.start_at AND a.submitted_at < w.end_at
                    AND a.submitted_at <= {cutoff} AND a.approx_band IS NOT NULL
                ORDER BY a.submitted_at DESC, a.id DESC
                LIMIT 1
            ) latest ON TRUE
            ORDER BY w.week_start
            """).ToListAsync(ct);
        TrendRow first = rows[0];
        ExamDashboardBandDto? current = first.LatestAttemptId is { } id && first.LatestSubmittedAt is { } at
            && first.LatestEstimatedBand is { } band ? new(id, at, band) : null;
        return new(current, [.. rows.Select(row => new ExamDashboardWeeklyBandDto(row.WeekStart, row.AttemptId, row.EstimatedBand))]);
    }

    public async Task<ExamDashboardAccuracyDto> GetAccuracyAsync(
        Guid owner, DateTimeOffset start, DateTimeOffset end, DateTimeOffset cutoff, CancellationToken ct)
    {
        // Both totals and the type breakdown observe the same statement snapshot during concurrent finalization.
        List<AccuracyRow> rows = await context.Database.SqlQuery<AccuracyRow>($"""
            WITH eligible AS (
                SELECT id, passage_id, raw_score, total_questions FROM exams.attempts
                WHERE user_id = {owner} AND status = 'Submitted' AND started_at <= {cutoff}
                    AND submitted_at <= {cutoff} AND submitted_at >= {start} AND submitted_at < {end}
            ), totals AS (
                SELECT COALESCE(SUM(raw_score), 0)::bigint AS correct,
                    COALESCE(SUM(total_questions), 0)::bigint AS total,
                    COUNT(*) FILTER (WHERE raw_score IS NULL OR total_questions IS NULL) AS incomplete
                FROM eligible
            ), types AS (
                SELECT q.type, COUNT(*) AS total,
                    COUNT(*) FILTER (WHERE answer.is_correct IS TRUE) AS correct
                FROM eligible a JOIN content.questions q ON q.passage_id = a.passage_id AND q.status = 'Published'
                LEFT JOIN exams.attempt_answers answer ON answer.attempt_id = a.id AND answer.question_id = q.id
                GROUP BY q.type
            )
            SELECT totals.correct AS "CorrectAnswers", totals.total AS "TotalQuestions", totals.incomplete AS "Incomplete",
                types.type AS "QuestionType", types.correct AS "TypeCorrectAnswers", types.total AS "TypeTotalQuestions"
            FROM totals LEFT JOIN types ON TRUE
            """).ToListAsync(ct);
        AccuracyRow totals = rows[0];
        if (totals.Incomplete > 0)
        {
            throw new InvalidOperationException("A submitted Reading attempt is missing stored scores.");
        }
        return new(totals.CorrectAnswers, totals.TotalQuestions, [.. rows.Where(row => row.QuestionType is not null)
            .Select(row => new ExamDashboardTypeCountsDto(Enum.Parse<QuestionType>(row.QuestionType!),
                row.TypeCorrectAnswers!.Value, row.TypeTotalQuestions!.Value))]);
    }

    public Task<Guid?> FindLatestSubmittedIdAsync(Guid owner, DateTimeOffset cutoff, CancellationToken ct) =>
        Submitted(owner, cutoff).OrderByDescending(attempt => attempt.SubmittedAt).ThenByDescending(attempt => attempt.Id)
            .Select(attempt => (Guid?)attempt.Id).FirstOrDefaultAsync(ct);

    private sealed record TrendRow(DateOnly WeekStart, Guid? AttemptId, decimal? EstimatedBand,
        Guid? LatestAttemptId, DateTimeOffset? LatestSubmittedAt, decimal? LatestEstimatedBand);
    private sealed record AccuracyRow(long CorrectAnswers, long TotalQuestions, long Incomplete,
        string? QuestionType, long? TypeCorrectAnswers, long? TypeTotalQuestions);
}
