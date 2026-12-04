using System.Data;
using BandUp.Application.Features.Vocabulary.Trainer;
using BandUp.Domain.Exams;
using BandUp.Domain.Learning;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal sealed class EfParaphraseTrainerStore(BandUpDbContext context) : IParaphraseTrainerStore
{
    public Task<Attempt?> FindGradedAttemptAsync(Guid userId, Guid attemptId, CancellationToken ct) =>
        context.Attempts.AsNoTracking().Include(attempt => attempt.Answers).SingleOrDefaultAsync(attempt =>
            attempt.Id == attemptId && attempt.UserId == userId && attempt.Status == AttemptStatus.Submitted
            && attempt.SubmittedAt != null && attempt.RawScore != null, ct);

    public async Task<IReadOnlyList<TrainerCandidate>> SelectDueAsync(Guid userId, DateOnly today, CancellationToken ct) =>
        await ParaphraseExerciseContent.DueReviews(context, userId, today)
            .OrderBy(review => review.DueDate).ThenBy(review => review.ParaphrasePairId)
            .Select(review => new TrainerCandidate(review.ParaphrasePairId!.Value, review.DueDate))
            .Take(ParaphraseTrainerSession.MaxExercises).ToListAsync(ct);

    public async Task<IReadOnlyList<TrainerCandidate>?> SelectLessonAsync(Guid userId, Guid lessonId, CancellationToken ct)
    {
        if (!await context.Lessons.AnyAsync(lesson =>
            lesson.Id == lessonId && lesson.Status == LessonStatus.Published, ct))
        {
            return null;
        }

        return await ProjectCandidates(userId,
                PrioritizeUnenrolled(userId, ParaphraseExerciseContent.EligibleForLesson(context, lessonId)))
            .Take(ParaphraseTrainerSession.MaxExercises).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<TrainerCandidate>> SelectGeneralAsync(Guid userId, CancellationToken ct) =>
        await ProjectCandidates(userId, PrioritizeUnenrolled(userId,
                ParaphraseExerciseContent.Eligible(context).Where(pair => pair.QuestionId == null && pair.LessonId == null)))
            .Take(ParaphraseTrainerSession.MaxExercises).ToListAsync(ct);

    private IOrderedQueryable<ParaphrasePair> PrioritizeUnenrolled(Guid userId, IQueryable<ParaphrasePair> pairs)
    {
        var reviews = Reviews(userId);
        return pairs.OrderBy(pair => reviews.Any(review => review.ParaphrasePairId == pair.Id))
            .ThenBy(pair => pair.Id);
    }

    public async Task<IReadOnlyList<TrainerCandidate>> SelectContextualAsync(
        Guid userId, Guid[] questionIds, Guid[] lessonIds, CancellationToken ct)
    {
        var eligible = ParaphraseExerciseContent.Eligible(context);
        List<TrainerCandidate> selected = [];
        if (questionIds.Length > 0)
        {
            var reviews = Reviews(userId);
            var direct = from pair in eligible
                         join question in context.Questions on pair.QuestionId equals (Guid?)question.Id
                         where questionIds.Contains(question.Id)
                         orderby reviews.Any(review => review.ParaphrasePairId == pair.Id), question.SortOrder, pair.Id
                         select pair;
            selected = await ProjectCandidates(userId, direct).Take(ParaphraseTrainerSession.MaxExercises).ToListAsync(ct);
        }

        if (selected.Count < ParaphraseTrainerSession.MaxExercises && lessonIds.Length > 0)
        {
            Guid[] used = [.. selected.Select(item => item.PairId)];
            var mapped = eligible.Where(pair => pair.LessonId.HasValue && lessonIds.Contains(pair.LessonId.Value)
                && !used.Contains(pair.Id)).OrderBy(pair => pair.Id);
            selected.AddRange(await ProjectCandidates(userId, mapped)
                .Take(ParaphraseTrainerSession.MaxExercises - selected.Count).ToListAsync(ct));
        }

        return selected;
    }

    public async Task<(ParaphraseTrainerSession Session, IReadOnlyDictionary<Guid, TrainerContent> Content)?>
        RecoverSessionAsync(Guid userId, Guid sessionId, CancellationToken ct)
    {
        // An answer may commit between these reads. Both must see the same PostgreSQL snapshot.
        await using var snapshot = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var session = await context.ParaphraseTrainerSessions.AsNoTracking().Include(item => item.Exercises)
            .SingleOrDefaultAsync(item => item.Id == sessionId && item.UserId == userId, ct);
        if (session is null)
        {
            return null;
        }

        var content = await ReadContentAsync(userId, [.. session.Exercises.Select(item => item.ParaphrasePairId)], ct);
        await snapshot.CommitAsync(ct);
        return (session, content);
    }

    public async Task<ParaphraseTrainerSession?> LockSessionAsync(Guid userId, Guid sessionId, CancellationToken ct)
    {
        var locked = await context.Database.SqlQuery<Guid>($"""
            SELECT id FROM vocabulary.paraphrase_trainer_sessions
            WHERE id = {sessionId} AND user_id = {userId}
            FOR NO KEY UPDATE
            """).ToListAsync(ct);
        return locked.Count == 0 ? null : await context.ParaphraseTrainerSessions.Include(session => session.Exercises)
            .SingleAsync(session => session.Id == sessionId && session.UserId == userId, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, TrainerContent>> ReadContentAsync(
        Guid userId, Guid[] pairIds, CancellationToken ct)
    {
        var eligible = ParaphraseExerciseContent.Eligible(context);
        var reviews = Reviews(userId);
        return await context.ParaphrasePairs.AsNoTracking().Where(pair => pairIds.Contains(pair.Id))
            .Select(pair => new TrainerContent(pair, eligible.Any(item => item.Id == pair.Id),
                reviews.Where(review => review.ParaphrasePairId == pair.Id)
                    .Select(review => (DateOnly?)review.DueDate).FirstOrDefault()))
            .ToDictionaryAsync(item => item.Pair.Id, ct);
    }

    public async Task<ParaphrasePair?> LockEligiblePairAsync(Guid pairId, CancellationToken ct)
    {
        // Match Admin's pair-before-links order and hold publication stable until the answer commits.
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM vocabulary.paraphrase_pairs WHERE id = {pairId} FOR SHARE", ct);
        var pair = await context.ParaphrasePairs.AsNoTracking().SingleOrDefaultAsync(item => item.Id == pairId, ct);
        if (pair is null || !pair.IsTrainerEligible)
        {
            return null;
        }

        var links = await ParaphraseExerciseContent.LockLinksAsync(context, pair.QuestionId, pair.LessonId, ct);
        return (pair.QuestionId == null || links.QuestionPublished == true)
            && (pair.LessonId == null || links.LessonPublished == true) ? pair : null;
    }

    public async Task<ReviewItem?> LockReviewAsync(Guid userId, Guid pairId, CancellationToken ct)
    {
        // Serialize both first enrollment (no row yet) and existing reviews for this learner and pair.
        string key = $"vocabulary:paraphrase:{userId:N}:{pairId:N}";
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        var locked = await context.Database.SqlQuery<Guid>($"""
            SELECT id FROM vocabulary.review_items WHERE user_id = {userId}
                AND paraphrase_pair_id = {pairId} AND item_type = {nameof(ReviewItemType.Paraphrase)}
            FOR NO KEY UPDATE
            """).ToListAsync(ct);
        return locked.Count == 0 ? null : await context.ReviewItems.SingleAsync(item => item.Id == locked[0], ct);
    }

    public void AddSession(ParaphraseTrainerSession session) => context.ParaphraseTrainerSessions.Add(session);

    public void AddReview(ReviewItem review) => context.ReviewItems.Add(review);

    public void AddReviewEvent(ReviewEvent completion) => context.ReviewEvents.Add(completion);

    private IQueryable<TrainerCandidate> ProjectCandidates(Guid userId, IQueryable<ParaphrasePair> pairs)
    {
        var reviews = Reviews(userId);
        return pairs.Select(pair => new TrainerCandidate(pair.Id,
            reviews.Where(review => review.ParaphrasePairId == pair.Id)
                .Select(review => (DateOnly?)review.DueDate).FirstOrDefault()));
    }

    private IQueryable<ReviewItem> Reviews(Guid userId) => context.ReviewItems.AsNoTracking()
        .Where(review => review.UserId == userId && review.ItemType == ReviewItemType.Paraphrase);
}
