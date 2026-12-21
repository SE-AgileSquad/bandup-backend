using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using FluentValidation;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record ListListeningRecordingsQuery(
    int Page = 1, int PageSize = PageRequest.DefaultPageSize, int? Part = null)
    : IQuery<PagedResult<ListeningRecordingSummary>>;

public sealed class ListListeningRecordingsValidator : AbstractValidator<ListListeningRecordingsQuery>
{
    public ListListeningRecordingsValidator() =>
        RuleFor(query => query.Part).Must(part => part is null or (>= 1 and <= 4))
            .WithMessage("Part must be between 1 and 4.").OverridePropertyName("part");
}

public sealed class ListListeningRecordingsHandler(
    ICurrentUser currentUser, IListeningContentReader? content = null)
    : IQueryHandler<ListListeningRecordingsQuery, PagedResult<ListeningRecordingSummary>>
{
    public async Task<Result<PagedResult<ListeningRecordingSummary>>> HandleAsync(
        ListListeningRecordingsQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<PagedResult<ListeningRecordingSummary>>.Failure(ListeningErrors.Unauthorized());
        }

        if (content is null)
        {
            return Result<PagedResult<ListeningRecordingSummary>>.Failure(ListeningErrors.ContentUnavailable());
        }

        var page = new PageRequest(query.Page, query.PageSize);
        var recordings = await content.ListPublishedAsync(page, query.Part, cancellationToken);
        return Result<PagedResult<ListeningRecordingSummary>>.Success(recordings);
    }
}
