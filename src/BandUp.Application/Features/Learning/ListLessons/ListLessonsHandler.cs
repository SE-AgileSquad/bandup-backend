using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Learning.ListLessons;

public sealed class ListLessonsHandler(ILessonQueries lessonQueries, ICurrentUser currentUser, TimeProvider clock)
    : IQueryHandler<ListLessonsQuery, PagedResult<LessonSummaryDto>>
{
    public async Task<Result<PagedResult<LessonSummaryDto>>> HandleAsync(
        ListLessonsQuery query,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<PagedResult<LessonSummaryDto>>.Failure(Error.Unauthorized("Sign in to access this resource."));
        }

        PagedResult<LessonSummaryDto> page = await lessonQueries.ListPublishedLessonsAsync(
            userId,
            clock.GetUtcNow(),
            query.QuestionType,
            new PageRequest(query.Page, query.PageSize),
            cancellationToken);

        return Result<PagedResult<LessonSummaryDto>>.Success(page);
    }
}
