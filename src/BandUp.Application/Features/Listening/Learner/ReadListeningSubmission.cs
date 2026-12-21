using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record GetListeningResultQuery(Guid AttemptId) : IQuery<ListeningResultDto>;
public sealed record GetListeningReviewQuery(Guid AttemptId) : IQuery<ListeningReviewDto>;

public sealed class ReadListeningSubmissionHandler(
    ICurrentUser currentUser, IListeningAttemptStore? attempts = null, IListeningContentReader? content = null)
    : IQueryHandler<GetListeningResultQuery, ListeningResultDto>, IQueryHandler<GetListeningReviewQuery, ListeningReviewDto>
{
    public async Task<Result<ListeningResultDto>> HandleAsync(GetListeningResultQuery query, CancellationToken cancellationToken)
    {
        var result = await ReadSubmittedAsync(query.AttemptId, cancellationToken);
        return result.IsSuccess ? Result<ListeningResultDto>.Success(ListeningResultDto.From(result.Value))
            : Result<ListeningResultDto>.Failure(result.Error!);
    }

    public async Task<Result<ListeningReviewDto>> HandleAsync(GetListeningReviewQuery query, CancellationToken cancellationToken)
    {
        var result = await ReadSubmittedAsync(query.AttemptId, cancellationToken);
        if (result.IsFailure)
        {
            return Result<ListeningReviewDto>.Failure(result.Error!);
        }

        var attempt = result.Value;
        var recording = content is null ? null : await content.GetVersionAsync(attempt.RecordingVersionId, cancellationToken);
        if (recording is null || !ListeningAttemptContent.Matches(recording, attempt) ||
            attempt.Answers.Count != ListeningAttempt.QuestionsPerPart || attempt.Answers.Any(answer => answer.Outcome is null) ||
            !attempt.Answers.Select(answer => answer.AnswerSlotId).ToHashSet().SetEquals(recording.Questions.Select(question => question.AnswerSlotId)))
        {
            return Result<ListeningReviewDto>.Failure(ListeningErrors.ContentUnavailable());
        }

        return Result<ListeningReviewDto>.Success(ListeningReviewDto.From(attempt, recording));
    }

    private async Task<Result<ListeningAttempt>> ReadSubmittedAsync(Guid attemptId, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<ListeningAttempt>.Failure(ListeningErrors.Unauthorized());
        }
        if (attempts is null)
        {
            return Result<ListeningAttempt>.Failure(ListeningErrors.AttemptsUnavailable());
        }

        var attempt = await attempts.GetOwnedAsync(userId, attemptId, cancellationToken);
        if (attempt is null || attempt.UserId != userId)
        {
            return Result<ListeningAttempt>.Failure(ListeningErrors.AttemptNotFound());
        }
        if (attempt.Status != ListeningAttemptStatus.Submitted)
        {
            return Result<ListeningAttempt>.Failure(ListeningErrors.AttemptNotSubmitted());
        }

        return Result<ListeningAttempt>.Success(attempt);
    }
}
