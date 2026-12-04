using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;
using FluentValidation;

namespace BandUp.Application.Features.Vocabulary.Admin;

public sealed record ListParaphraseExercisesQuery(PageRequest Page, ParaphrasePairStatus? Status)
    : IQuery<PagedResult<ParaphraseExerciseDetails>>;

public sealed record GetParaphraseExerciseQuery(Guid Id) : IQuery<ParaphraseExerciseDetails>;

public sealed class ListParaphraseExercisesValidator : AbstractValidator<ListParaphraseExercisesQuery>
{
    public ListParaphraseExercisesValidator() =>
        RuleFor(query => query.Status).IsInEnum().OverridePropertyName("status");
}

public sealed class ReadParaphraseExercisesHandler(IAdminParaphraseExerciseStore store)
    : IQueryHandler<ListParaphraseExercisesQuery, PagedResult<ParaphraseExerciseDetails>>,
      IQueryHandler<GetParaphraseExerciseQuery, ParaphraseExerciseDetails>
{
    public async Task<Result<PagedResult<ParaphraseExerciseDetails>>> HandleAsync(
        ListParaphraseExercisesQuery query, CancellationToken cancellationToken) =>
        Result<PagedResult<ParaphraseExerciseDetails>>.Success(
            await store.ListAsync(query.Page, query.Status, cancellationToken));

    public async Task<Result<ParaphraseExerciseDetails>> HandleAsync(
        GetParaphraseExerciseQuery query, CancellationToken cancellationToken)
    {
        ParaphraseExerciseDetails? exercise = await store.GetAsync(query.Id, cancellationToken);
        return exercise is null
            ? Result<ParaphraseExerciseDetails>.Failure(Error.NotFound("The paraphrase pair was not found."))
            : Result<ParaphraseExerciseDetails>.Success(exercise);
    }
}
