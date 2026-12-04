using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using FluentValidation;

namespace BandUp.Application.Features.Exams.Mistakes;

public sealed record ListMistakesQuery(
    QuestionType? QuestionType, ReadingErrorPattern? ErrorPattern, MistakePracticeStatus? PracticeStatus,
    int Page, int PageSize) : IQuery<PagedResult<MistakeItem>>;

public sealed record GetMistakeQuery(Guid AttemptId, Guid QuestionId) : IQuery<MistakeDetail>;

public sealed class ListMistakesValidator : AbstractValidator<ListMistakesQuery>
{
    public ListMistakesValidator()
    {
        RuleFor(query => query.QuestionType).IsInEnum().OverridePropertyName("questionType");
        RuleFor(query => query.ErrorPattern).IsInEnum().OverridePropertyName("errorPattern");
        RuleFor(query => query.PracticeStatus).IsInEnum().OverridePropertyName("practiceStatus");
    }
}

public sealed class ReadMistakesHandler(ICurrentUser currentUser, IMistakeStore store)
    : IQueryHandler<ListMistakesQuery, PagedResult<MistakeItem>>, IQueryHandler<GetMistakeQuery, MistakeDetail>
{
    public async Task<Result<PagedResult<MistakeItem>>> HandleAsync(
        ListMistakesQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } owner || owner == Guid.Empty)
        {
            return Result<PagedResult<MistakeItem>>.Failure(Error.Unauthorized("Sign in to access your mistakes."));
        }

        return Result<PagedResult<MistakeItem>>.Success(await store.ListAsync(owner, query, cancellationToken));
    }

    public async Task<Result<MistakeDetail>> HandleAsync(GetMistakeQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } owner || owner == Guid.Empty)
        {
            return Result<MistakeDetail>.Failure(Error.Unauthorized("Sign in to access your mistakes."));
        }

        MistakeDetail? detail = await store.FindAsync(owner, query.AttemptId, query.QuestionId, cancellationToken);
        return detail is null
            ? Result<MistakeDetail>.Failure(Error.NotFound("The mistake was not found."))
            : Result<MistakeDetail>.Success(detail);
    }
}
