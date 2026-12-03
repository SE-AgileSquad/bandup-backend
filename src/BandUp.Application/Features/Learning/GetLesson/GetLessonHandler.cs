using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Learning.GetLesson;

public sealed class GetLessonHandler(ILessonQueries lessonQueries, ICurrentUser currentUser, TimeProvider clock)
    : IQueryHandler<GetLessonQuery, LessonDto>
{
    public async Task<Result<LessonDto>> HandleAsync(GetLessonQuery query, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<LessonDto>.Failure(Error.Unauthorized("Sign in to access this resource."));
        }

        LessonDto? lesson = await lessonQueries.GetPublishedLessonAsync(
            userId, query.LessonId, clock.GetUtcNow(), cancellationToken);

        return lesson is null
            ? Result<LessonDto>.Failure(Error.NotFound("The lesson does not exist or is not available."))
            : Result<LessonDto>.Success(lesson);
    }
}
