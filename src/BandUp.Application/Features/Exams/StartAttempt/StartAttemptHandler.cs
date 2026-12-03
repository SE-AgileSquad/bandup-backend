using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Reading;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams.StartAttempt;

/// <summary>
/// Starts an attempt, or returns the one already running. The lock makes two simultaneous
/// starts (a double click, two tabs) take turns, so exactly one creates the attempt and the
/// other finds it; the partial unique index on the table is only the last line of defence.
/// </summary>
public sealed class StartAttemptHandler(
    ICurrentUser currentUser,
    IAttemptRepository attempts,
    IAnswerKeyQueries answerKeyQueries,
    IReadingQueries readingQueries,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
    : ICommandHandler<StartAttemptCommand, StartAttemptResult>
{
    public async Task<Result<StartAttemptResult>> HandleAsync(
        StartAttemptCommand command,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId || !currentUser.IsAuthenticated)
        {
            return Result<StartAttemptResult>.Failure(Error.Unauthorized("Sign in to access this resource."));
        }

        PassageDto? passage = await readingQueries.GetPublishedPassageAsync(command.PassageId, cancellationToken);

        if (passage is null)
        {
            return Result<StartAttemptResult>.Failure(
                Error.NotFound("The passage does not exist or is not available."));
        }

        await attempts.AcquireStartLockAsync(userId, command.PassageId, cancellationToken);

        // The advisory lock only serializes starts. Look up the ID without tracking the row,
        // then take the same row lock as submit and load its committed state. A submit can
        // finish while we wait, so check the status and the clock again under the lock.
        Guid? existingId = await attempts.FindInProgressIdAsync(userId, command.PassageId, cancellationToken);
        Attempt? existing = existingId is { } id
            ? await attempts.GetWithAnswersForUpdateAsync(id, cancellationToken)
            : null;
        DateTimeOffset now = timeProvider.GetUtcNow();

        if (existing is { Status: AttemptStatus.InProgress })
        {
            if (existing.CanAcceptAnswers(now))
            {
                return Result<StartAttemptResult>.Success(
                    new StartAttemptResult(AttemptStateDto.From(existing, now), false));
            }

            // The old attempt ran out of time and was never submitted. Close it first: the answers
            // it had saved are graded as of its deadline (or it expires if it had none). The
            // unique index allows only one in-progress attempt, so this must reach the database
            // before the new one is inserted.
            await AttemptClosing.CloseAsync(existing, answerKeyQueries, now, null, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        Attempt attempt = Attempt.Start(userId, command.PassageId, now, ExamRules.AttemptDuration);
        await attempts.AddAsync(attempt, cancellationToken);

        return Result<StartAttemptResult>.Success(
            new StartAttemptResult(AttemptStateDto.From(attempt, now), true));
    }
}
