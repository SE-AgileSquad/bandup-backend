using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Content;
using BandUp.Domain.Learning;
using FluentValidation;
namespace BandUp.Application.Features.Learning.Admin;
public sealed record LessonSuggestionsQuery(PageRequest Page, QuestionType? QuestionType, string? Search = null)
    : IQuery<PagedResult<LessonSummary>>;
public sealed class LessonSuggestionsValidator : AbstractValidator<LessonSuggestionsQuery>
{
    public LessonSuggestionsValidator()
    {
        RuleFor(query => query.QuestionType).Must(type => type.HasValue && Enum.IsDefined(type.Value))
            .WithMessage("A supported question type is required.").OverridePropertyName("questionType");
        RuleFor(query => query.Search).MaximumLength(320).OverridePropertyName("search");
    }
}
public sealed class LessonSuggestionsHandler(IAdminLessonStore store)
    : IQueryHandler<LessonSuggestionsQuery, PagedResult<LessonSummary>>
{
    public async Task<Result<PagedResult<LessonSummary>>> HandleAsync(LessonSuggestionsQuery query, CancellationToken ct) =>
        Result<PagedResult<LessonSummary>>.Success(await store.ListAsync(query.Page, LessonStatus.Published,
            query.Search?.Trim(), query.QuestionType, ct));
}
