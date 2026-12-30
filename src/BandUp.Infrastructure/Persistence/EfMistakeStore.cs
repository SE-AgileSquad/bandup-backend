using System.Data;
using BandUp.Application.Common;
using BandUp.Application.Features.Exams.Mistakes;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal sealed class EfMistakeStore(BandUpDbContext context) : IMistakeStore
{
    public Task<int> CountNeedingPracticeAsync(Guid owner, CancellationToken cancellationToken) =>
        WithProgress(Occurrences(owner)).CountAsync(row => row.LastIsCorrect == null || row.LastIsCorrect == false,
            cancellationToken);

    public async Task<PagedResult<MistakeItem>> ListAsync(
        Guid owner, ListMistakesQuery query, CancellationToken cancellationToken)
    {
        await using var snapshot = await context.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        PageRequest page = new(query.Page, query.PageSize);
        long skip = (page.Page - 1L) * page.PageSize;
        IQueryable<MistakeRow> rows = WithProgress(Occurrences(owner));
        if (query.QuestionType is { } type)
        {
            rows = rows.Where(row => row.Type == type);
        }

        rows = query.PracticeStatus switch
        {
            MistakePracticeStatus.NotPracticed => rows.Where(row => row.LastIsCorrect == null),
            MistakePracticeStatus.NeedsPractice => rows.Where(row => row.LastIsCorrect == false),
            MistakePracticeStatus.AnsweredCorrectly => rows.Where(row => row.LastIsCorrect == true),
            _ => rows,
        };

        PagedResult<MistakeItem> result;
        if (query.ErrorPattern is { } pattern)
        {
            result = await FilterByPatternAsync(rows, pattern, page, skip, cancellationToken);
        }
        else
        {
            int total = await rows.CountAsync(cancellationToken);
            List<MistakeRow> selected = skip >= total ? [] :
                await Ordered(rows).Skip((int)skip).Take(page.PageSize).ToListAsync(cancellationToken);
            result = PagedResult<MistakeItem>.Create(
                selected.Select(row => row.ToItem(row.Classify())).ToArray(), page, total);
        }

        await snapshot.CommitAsync(cancellationToken);
        return result;
    }

    private static async Task<PagedResult<MistakeItem>> FilterByPatternAsync(
        IQueryable<MistakeRow> rows, ReadingErrorPattern pattern, PageRequest page, long skip,
        CancellationToken cancellationToken)
    {
        // Use the domain classifier for exact .NET normalization, even for legacy Unicode answers.
        // Keyset batches keep the read bounded while the count and page are computed over all matches.
        const int batchSize = PageRequest.MaxPageSize;
        List<MistakeItem> selected = new(page.PageSize);
        int total = 0;
        MistakeRow? cursor = null;
        while (true)
        {
            IQueryable<MistakeRow> batch = rows;
            if (cursor is not null)
            {
                DateTimeOffset submittedAt = cursor.SubmittedAt;
                Guid attemptId = cursor.AttemptId;
                Guid questionId = cursor.QuestionId;
                batch = batch.Where(row => EF.Functions.LessThan(
                    ValueTuple.Create(row.SubmittedAt, row.AttemptId, row.QuestionId),
                    ValueTuple.Create(submittedAt, attemptId, questionId)));
            }

            List<MistakeRow> matches = await Ordered(batch).Take(batchSize).ToListAsync(cancellationToken);
            foreach (MistakeRow row in matches)
            {
                if (row.Classify() != pattern)
                {
                    continue;
                }

                if (total >= skip && selected.Count < page.PageSize)
                {
                    selected.Add(row.ToItem(pattern));
                }

                total++;
            }

            if (matches.Count < batchSize)
            {
                return PagedResult<MistakeItem>.Create(selected, page, total);
            }

            cursor = matches[^1];
        }
    }

    public async Task<MistakeDetail?> FindAsync(
        Guid owner, Guid attemptId, Guid questionId, CancellationToken cancellationToken)
    {
        var historical = await Occurrence(owner, attemptId, questionId)
            .Select(row => new { row.Passage.Id, row.Passage.Version, row.Passage.Title, row.Passage.Body,
                row.Question.Type, row.Question.Prompt, row.Question.Settings, row.Passage.HeadingLayout })
            .SingleOrDefaultAsync(cancellationToken);
        if (historical is null)
        {
            return null;
        }

        MistakePracticeProgress progress = await ReadProgressAsync(owner, attemptId, questionId, cancellationToken);
        return new MistakeDetail(attemptId, questionId, historical.Id, historical.Version, historical.Title,
            historical.Body, historical.Type, historical.Prompt, progress)
        {
            Options = historical.Settings?.Options,
            WordLimit = historical.Settings?.WordLimit,
            HeadingLayout = historical.Type == QuestionType.MatchingHeadings ? historical.HeadingLayout : null,
            HeadingGroupId = historical.Settings?.HeadingGroupId,
            ParagraphId = historical.Settings?.ParagraphId,
        };
    }

    public async Task<MistakeRetryKey?> FindKeyAsync(
        Guid owner, Guid attemptId, Guid questionId, CancellationToken cancellationToken)
    {
        var historical = await Occurrence(owner, attemptId, questionId)
            .Select(row => new { row.Question.Type, row.Key.CorrectAnswer, row.Question.Settings, row.Passage.HeadingLayout,
                Variants = EF.Property<List<string>>(row.Key, "_acceptedVariants"),
                row.Question.Explanation, row.Question.EvidenceSentence, row.Question.UnspecifiedPart })
            .SingleOrDefaultAsync(cancellationToken);

        return historical is null ? null : new MistakeRetryKey(
            new ScoringKey(questionId, historical.Type, historical.CorrectAnswer, historical.Variants)
            {
                Settings = historical.Settings,
                HeadingOptions = historical.HeadingLayout?.FindGroup(historical.Settings?.HeadingGroupId)?.Headings,
            },
            historical.Explanation, historical.EvidenceSentence, historical.UnspecifiedPart);
    }

    public Task LockRetryAsync(Guid attemptId, Guid questionId, CancellationToken cancellationToken)
    {
        // Serialize the occurrence before reading the idempotency key and retry progress.
        string key = $"exams:mistake-retry:{attemptId:N}:{questionId:N}";
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    public Task<MistakeRetry?> FindRetryAsync(
        Guid attemptId, Guid questionId, string idempotencyKey, CancellationToken cancellationToken) =>
        context.MistakeRetries.AsNoTracking().SingleOrDefaultAsync(retry =>
            retry.AttemptId == attemptId && retry.QuestionId == questionId && retry.IdempotencyKey == idempotencyKey,
            cancellationToken);

    public async Task<MistakePracticeProgress> ReadProgressAsync(
        Guid owner, Guid attemptId, Guid questionId, CancellationToken cancellationToken)
    {
        MistakeRow row = await WithProgress(Occurrence(owner, attemptId, questionId)).SingleAsync(cancellationToken);
        return row.ToProgress();
    }

    public void Add(MistakeRetry retry) => context.MistakeRetries.Add(retry);

    private IQueryable<Candidate> Occurrence(Guid owner, Guid attemptId, Guid questionId) =>
        Occurrences(owner).Where(row => row.Attempt.Id == attemptId && row.Question.Id == questionId);

    private IQueryable<Candidate> Occurrences(Guid owner) =>
        from attempt in context.Attempts.AsNoTracking()
        join passage in context.Passages.AsNoTracking() on attempt.PassageId equals passage.Id
        join question in context.Questions.AsNoTracking() on passage.Id equals question.PassageId
        join key in context.AnswerKeys.AsNoTracking() on question.Id equals key.QuestionId
        join answer in context.AttemptAnswers.AsNoTracking()
            on new { AttemptId = attempt.Id, QuestionId = question.Id }
            equals new { answer.AttemptId, answer.QuestionId } into answers
        from answer in answers.DefaultIfEmpty()
        where attempt.UserId == owner && attempt.Status == AttemptStatus.Submitted && attempt.SubmittedAt != null
            && question.Status == QuestionStatus.Published
            && (answer == null || answer.IsCorrect == false)
        select new Candidate { Attempt = attempt, Passage = passage, Question = question, Key = key, Answer = answer };

    private IQueryable<MistakeRow> WithProgress(IQueryable<Candidate> candidates) =>
        candidates.Select(row => new MistakeRow
        {
            AttemptId = row.Attempt.Id,
            QuestionId = row.Question.Id,
            PassageTitle = row.Passage.Title,
            Type = row.Question.Type,
            SubmittedAt = row.Attempt.SubmittedAt!.Value,
            CorrectAnswer = row.Key.CorrectAnswer,
            Settings = row.Question.Settings,
            OriginalAnswer = row.Answer == null ? null : row.Answer.SelectedAnswer,
            RetryCount = context.MistakeRetries.Count(retry =>
                retry.AttemptId == row.Attempt.Id && retry.QuestionId == row.Question.Id),
            CorrectRetryCount = context.MistakeRetries.Count(retry =>
                retry.AttemptId == row.Attempt.Id && retry.QuestionId == row.Question.Id && retry.IsCorrect),
            LastRetriedAt = context.MistakeRetries
                .Where(retry => retry.AttemptId == row.Attempt.Id && retry.QuestionId == row.Question.Id)
                .Max(retry => (DateTimeOffset?)retry.RetriedAt),
            LastIsCorrect = context.MistakeRetries
                .Where(retry => retry.AttemptId == row.Attempt.Id && retry.QuestionId == row.Question.Id)
                .OrderByDescending(retry => retry.RetriedAt).ThenByDescending(retry => retry.Id)
                .Select(retry => (bool?)retry.IsCorrect).FirstOrDefault(),
        });

    private static IOrderedQueryable<MistakeRow> Ordered(IQueryable<MistakeRow> rows) =>
        rows.OrderByDescending(row => row.SubmittedAt).ThenByDescending(row => row.AttemptId)
            .ThenByDescending(row => row.QuestionId);

    private sealed class Candidate
    {
        public required Attempt Attempt { get; init; }
        public required Passage Passage { get; init; }
        public required Question Question { get; init; }
        public required AnswerKey Key { get; init; }
        public AttemptAnswer? Answer { get; init; }
    }

    private sealed class MistakeRow
    {
        public Guid AttemptId { get; init; }
        public Guid QuestionId { get; init; }
        public required string PassageTitle { get; init; }
        public QuestionType Type { get; init; }
        public DateTimeOffset SubmittedAt { get; init; }
        public required string CorrectAnswer { get; init; }
        public ReadingQuestionSettings? Settings { get; init; }
        public string? OriginalAnswer { get; init; }
        public int RetryCount { get; init; }
        public int CorrectRetryCount { get; init; }
        public DateTimeOffset? LastRetriedAt { get; init; }
        public bool? LastIsCorrect { get; init; }

        public ReadingErrorPattern? Classify() =>
            ReadingErrorClassifier.Classify(Type, CorrectAnswer, OriginalAnswer, false, Settings?.WordLimit);

        public MistakePracticeProgress ToProgress() =>
            MistakePracticeProgress.From(RetryCount, CorrectRetryCount, LastRetriedAt, LastIsCorrect);

        public MistakeItem ToItem(ReadingErrorPattern? pattern) =>
            new(AttemptId, QuestionId, PassageTitle, Type, pattern, SubmittedAt, ToProgress());
    }
}
