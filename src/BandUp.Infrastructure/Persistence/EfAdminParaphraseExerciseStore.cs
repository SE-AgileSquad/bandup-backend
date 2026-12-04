using BandUp.Application.Common;
using BandUp.Application.Features.Vocabulary.Admin;
using BandUp.Domain.Vocabulary;
using Microsoft.EntityFrameworkCore;

namespace BandUp.Infrastructure.Persistence;

internal sealed class EfAdminParaphraseExerciseStore(BandUpDbContext context) : IAdminParaphraseExerciseStore
{
    public Task<PagedResult<ParaphraseExerciseDetails>> ListAsync(
        PageRequest page, ParaphrasePairStatus? status, CancellationToken cancellationToken)
    {
        IQueryable<ParaphrasePair> pairs = context.ParaphrasePairs.AsNoTracking();
        if (status.HasValue)
        {
            pairs = pairs.Where(pair => pair.Status == status.Value);
        }

        return EfStoreOperations.ReadPageAsync(Project(pairs.OrderByDescending(pair => pair.Id)), page, cancellationToken);
    }

    public Task<ParaphraseExerciseDetails?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        Project(context.ParaphrasePairs.AsNoTracking().Where(pair => pair.Id == id)).SingleOrDefaultAsync(cancellationToken);

    public async Task<ParaphrasePair?> LoadForUpdateAsync(Guid id, CancellationToken cancellationToken)
    {
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM vocabulary.paraphrase_pairs WHERE id = {id} FOR NO KEY UPDATE", cancellationToken);
        return await context.ParaphrasePairs.SingleOrDefaultAsync(pair => pair.Id == id, cancellationToken);
    }

    public Task<ParaphraseExerciseLinks> LockLinksAsync(
        Guid? questionId, Guid? lessonId, CancellationToken cancellationToken) =>
        ParaphraseExerciseContent.LockLinksAsync(context, questionId, lessonId, cancellationToken);

    public void Add(ParaphrasePair pair) => context.ParaphrasePairs.Add(pair);

    private IQueryable<ParaphraseExerciseDetails> Project(IQueryable<ParaphrasePair> pairs)
    {
        var eligible = ParaphraseExerciseContent.Eligible(context);
        return pairs.Select(pair => new ParaphraseExerciseDetails(
            pair.Id, pair.SourceSentence, pair.EquivalentSentence, pair.DistractorOne, pair.DistractorTwo,
            pair.ExerciseExplanation, pair.QuestionId, pair.LessonId, pair.Status, pair.CreatedBy,
            pair.TrainerApprovedBy, pair.TrainerApprovedAt, pair.TrainerWithdrawnBy, pair.TrainerWithdrawnAt,
            eligible.Any(item => item.Id == pair.Id)));
    }
}
