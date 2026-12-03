using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity;
using BandUp.Domain.Learning;

namespace BandUp.Application.Features.Learning.CompleteLesson;

public sealed class CompleteLessonHandler(
    ICurrentUser currentUser, IUserRepository users, ILessonProgressStore store, TimeProvider clock)
    : ICommandHandler<CompleteLessonCommand, LessonCompletionDto>
{
    public async Task<Result<LessonCompletionDto>> HandleAsync(CompleteLessonCommand command, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty
            || await users.GetByIdAsync(userId, cancellationToken) is not { IsActive: true })
        {
            return Result<LessonCompletionDto>.Failure(Error.Unauthorized("Sign in to complete a lesson."));
        }

        if (command.LessonId == Guid.Empty)
        {
            return Result<LessonCompletionDto>.Failure(Error.NotFound("The lesson does not exist or is not available."));
        }

        LessonProgress completion = LessonProgress.Complete(userId, command.LessonId, clock.GetUtcNow());
        DateTimeOffset? completedAt = await store.CompletePublishedLessonAsync(completion, cancellationToken);
        return completedAt is { } time
            ? Result<LessonCompletionDto>.Success(new(command.LessonId, time))
            : Result<LessonCompletionDto>.Failure(Error.NotFound("The lesson does not exist or is not available."));
    }
}
