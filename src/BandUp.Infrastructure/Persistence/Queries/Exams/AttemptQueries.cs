using BandUp.Application.Common;
using BandUp.Application.Features.Exams;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence.Queries.Exams;

/// <summary>
/// Reads for the exam module that touch other modules' tables or span many attempts. Everything
/// is a plain read of the caller's own data or of approved content, and nothing here can reveal
/// an answer key.
/// </summary>
internal sealed class AttemptQueries(BandUpDbContext context) : IAttemptQueries
{
    public async Task<AttemptDashboardSummaryDto> GetDashboardSummaryAsync(
        Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        IQueryable<Attempt> owned = context.Attempts.AsNoTracking()
            .Where(attempt => attempt.UserId == userId && attempt.StartedAt <= now);
        IQueryable<Attempt> submitted = owned.Where(attempt => attempt.Status == AttemptStatus.Submitted
            && attempt.SubmittedAt <= now);
        int completed = await submitted.CountAsync(cancellationToken);
        bool hasStarted = await owned.AnyAsync(cancellationToken);
        AttemptDashboardLinkDto? resume = await (
            from attempt in owned
            join passage in context.Passages.AsNoTracking() on attempt.PassageId equals passage.Id
            where attempt.Status == AttemptStatus.InProgress && attempt.ExpiresAt > now
                && passage.Status == PassageStatus.Published
            orderby attempt.StartedAt descending, attempt.Id descending
            select new AttemptDashboardLinkDto(attempt.Id, passage.Title))
            .FirstOrDefaultAsync(cancellationToken);
        // Recommend the latest result only, rather than resurfacing an older mistake after a perfect result.
        var latest = await (
            from attempt in submitted
            join passage in context.Passages.AsNoTracking() on attempt.PassageId equals passage.Id
            orderby attempt.SubmittedAt descending, attempt.Id descending
            select new { attempt.Id, attempt.PassageId, passage.Title, attempt.RawScore, attempt.TotalQuestions,
                attempt.SubmittedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (latest is not { RawScore: { } score, TotalQuestions: { } total } || score >= total)
        {
            return new(completed, hasStarted, resume, null);
        }

        var rows = await (
            from question in context.Questions.AsNoTracking()
            join key in context.AnswerKeys.AsNoTracking() on question.Id equals key.QuestionId
            join answer in context.AttemptAnswers.AsNoTracking().Where(answer => answer.AttemptId == latest.Id)
                on question.Id equals answer.QuestionId into answers
            from answer in answers.DefaultIfEmpty()
            where question.PassageId == latest.PassageId && question.Status == QuestionStatus.Published
            select new { question.Id, question.Type, key.CorrectAnswer, question.Settings, SelectedAnswer = answer == null ? null : answer.SelectedAnswer,
                IsCorrect = answer != null && answer.IsCorrect == true })
            .ToListAsync(cancellationToken);
        ReadingAttemptDiagnostics diagnostics = ReadingAttemptDiagnostics.From(rows.Select(row =>
            (row.Type, row.IsCorrect, ReadingErrorClassifier.Classify(
                row.Type, row.CorrectAnswer, row.SelectedAnswer, row.IsCorrect, row.Settings?.WordLimit))));

        return new(completed, hasStarted, resume, new(latest.Id, latest.Title))
        {
            LatestMistakeAt = latest.SubmittedAt,
            MistakeQuestionIds = rows.Where(row => !row.IsCorrect).Select(row => row.Id).ToArray(),
            QuestionTypePerformance = diagnostics.QuestionTypePerformance,
            ErrorPatterns = diagnostics.ErrorPatterns,
        };
    }

    public Task<AttemptResultPassage> GetResultPassageAsync(Guid passageId, CancellationToken cancellationToken) =>
        context.Passages
            .AsNoTracking()
            .Where(passage => passage.Id == passageId)
            .Select(passage => new AttemptResultPassage(passage.Title, passage.Body, passage.Version, passage.HeadingLayout))
            .SingleAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<BandUp.Application.Features.Vocabulary.CatalogVocabularyDto>>> GetQuestionVocabularyAsync(
        Guid userId, IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken)
    {
        var rows = await (from link in context.QuestionVocabulary.AsNoTracking()
                          join word in context.VocabularyWords.AsNoTracking() on link.VocabularyId equals word.Id
                          where questionIds.Contains(link.QuestionId)
                          orderby word.Word, word.Id
                          select new { link.QuestionId, Item = new BandUp.Application.Features.Vocabulary.CatalogVocabularyDto(
                              word.Id, word.Word, word.Paraphrase, word.ContextSentence, word.IsActive,
                              context.VocabCards.Any(card => card.UserId == userId && card.VocabularyId == word.Id),
                              context.VocabCards.Where(card => card.UserId == userId && card.VocabularyId == word.Id)
                                  .Select(card => (Guid?)card.Id).SingleOrDefault()) }).ToListAsync(cancellationToken);
        return rows.GroupBy(row => row.QuestionId).ToDictionary(group => group.Key,
            group => (IReadOnlyList<BandUp.Application.Features.Vocabulary.CatalogVocabularyDto>)group.Select(row => row.Item).ToArray());
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<ParaphrasePairDto>>> GetApprovedParaphrasePairsAsync(
        IReadOnlyCollection<Guid> questionIds,
        CancellationToken cancellationToken)
    {
        if (questionIds.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<ParaphrasePairDto>>();
        }

        Guid[] ids = [.. questionIds];

        var rows = await context.ParaphrasePairs
            .AsNoTracking()
            .Where(pair => pair.Status == ParaphrasePairStatus.Approved
                && pair.QuestionId != null
                && ids.Contains(pair.QuestionId.Value))
            .OrderBy(pair => pair.Id)
            .Select(pair => new
            {
                QuestionId = pair.QuestionId!.Value,
                pair.Id,
                pair.SourceSentence,
                pair.EquivalentSentence,
            })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.QuestionId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<ParaphrasePairDto>)group
                    .Select(row => new ParaphrasePairDto(row.SourceSentence, row.EquivalentSentence, row.Id))
                    .ToList());
    }

    public async Task<PagedResult<AttemptHistoryItemDto>> ListSubmittedAsync(
        Guid userId,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        IQueryable<Attempt> submitted = context.Attempts
            .AsNoTracking()
            .Where(attempt => attempt.UserId == userId && attempt.Status == AttemptStatus.Submitted);

        int totalCount = await submitted.CountAsync(cancellationToken);

        List<AttemptHistoryItemDto> items = await (
                from attempt in submitted
                join passage in context.Passages.AsNoTracking() on attempt.PassageId equals passage.Id
                orderby attempt.SubmittedAt descending, attempt.Id
                select new AttemptHistoryItemDto(
                    attempt.Id,
                    attempt.PassageId,
                    passage.Title,
                    attempt.SubmittedAt ?? attempt.ExpiresAt,
                    attempt.RawScore ?? 0,
                    attempt.TotalQuestions ?? 0,
                    attempt.ApproxBand))
            .Skip(page.Skip)
            .Take(page.PageSize)
            .ToListAsync(cancellationToken);

        return PagedResult<AttemptHistoryItemDto>.Create(items, page, totalCount);
    }

    public async Task<IReadOnlyList<PassageAttemptSummaryDto>> GetPassageSummariesAsync(
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // A learner has a handful of attempts, so the rows are read once and judged against the
        // clock in memory: whether a sitting is still running depends on the deadline plus grace.
        var rows = await context.Attempts
            .AsNoTracking()
            .Where(attempt => attempt.UserId == userId && attempt.Status != AttemptStatus.Expired)
            .Select(attempt => new
            {
                attempt.Id,
                attempt.PassageId,
                attempt.Status,
                attempt.ExpiresAt,
                attempt.SubmittedAt,
                attempt.RawScore,
                attempt.TotalQuestions,
                attempt.ApproxBand,
            })
            .ToListAsync(cancellationToken);

        List<PassageAttemptSummaryDto> summaries = [];

        foreach (var passageRows in rows.GroupBy(row => row.PassageId))
        {
            var running = passageRows
                .Where(row => row.Status == AttemptStatus.InProgress
                    && now <= row.ExpiresAt + Attempt.SubmissionGrace)
                .OrderByDescending(row => row.ExpiresAt)
                .FirstOrDefault();

            if (running is not null)
            {
                TimeSpan remaining = running.ExpiresAt - now;
                int remainingSeconds = remaining > TimeSpan.Zero ? (int)Math.Ceiling(remaining.TotalSeconds) : 0;

                summaries.Add(new PassageAttemptSummaryDto(
                    passageRows.Key,
                    PassageAttemptState.InProgress,
                    running.Id,
                    remainingSeconds,
                    null,
                    null,
                    null,
                    null));

                continue;
            }

            var completed = passageRows
                .Where(row => row.Status == AttemptStatus.Submitted)
                .OrderByDescending(row => row.SubmittedAt)
                .ThenByDescending(row => row.Id)
                .FirstOrDefault();

            if (completed is not null)
            {
                summaries.Add(new PassageAttemptSummaryDto(
                    passageRows.Key,
                    PassageAttemptState.Completed,
                    completed.Id,
                    null,
                    completed.RawScore,
                    completed.TotalQuestions,
                    completed.ApproxBand,
                    completed.SubmittedAt));
            }
        }

        return [.. summaries.OrderBy(summary => summary.PassageId)];
    }
}
