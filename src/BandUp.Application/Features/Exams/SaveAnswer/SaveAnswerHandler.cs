using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Reading;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;

namespace BandUp.Application.Features.Exams.SaveAnswer;

/// <summary>
/// The expected refusals (not yours, already submitted, out of time, wrong question) are
/// returned here; the aggregate's own exceptions stay for programming errors. The attempt row
/// is locked while it is changed, so an autosave and a submit cannot interleave.
/// </summary>
public sealed class SaveAnswerHandler(
    ICurrentUser currentUser,
    IAttemptRepository attempts,
    IReadingQueries readingQueries,
    TimeProvider timeProvider)
    : ICommandHandler<SaveAnswerCommand, AttemptStateDto>
{
    public async Task<Result<AttemptStateDto>> HandleAsync(
        SaveAnswerCommand command,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId || !currentUser.IsAuthenticated)
        {
            return Result<AttemptStateDto>.Failure(Error.Unauthorized("Sign in to access this resource."));
        }

        Attempt? attempt = await attempts.GetWithAnswersForUpdateAsync(command.AttemptId, cancellationToken);

        if (attempt is null || attempt.UserId != userId)
        {
            return Result<AttemptStateDto>.Failure(ExamErrors.AttemptNotFound());
        }

        if (attempt.Status == AttemptStatus.Submitted)
        {
            return Result<AttemptStateDto>.Failure(ExamErrors.AttemptAlreadySubmitted());
        }

        DateTimeOffset now = timeProvider.GetUtcNow();

        if (!attempt.CanAcceptAnswers(now))
        {
            return Result<AttemptStateDto>.Failure(ExamErrors.AnswerAfterDeadline());
        }

        var slots = await readingQueries.GetAttemptAnswerSlotsAsync(attempt.PassageId, cancellationToken);
        var question = slots.FirstOrDefault(slot => slot.Id == command.QuestionId);
        if (question is null)
        {
            return Result<AttemptStateDto>.Failure(ExamErrors.QuestionNotInAttempt());
        }

        string? selectedAnswer = command.SelectedAnswer;
        if (question.Type.UsesOptionId() && !string.IsNullOrWhiteSpace(selectedAnswer))
        {
            if (QuestionOption.Find(question.Options, selectedAnswer) is not { } option)
            {
                return Result<AttemptStateDto>.Failure(ExamErrors.InvalidSelectedOption());
            }

            selectedAnswer = option.Id.ToString("D");
        }

        if (question.HeadingGroupId is { } groupId)
        {
            var groupSlots = slots.Where(slot => slot.HeadingGroupId == groupId).ToDictionary(slot => slot.Id, _ => groupId);
            if (attempt.ReusesHeading(groupSlots, [new(command.QuestionId, selectedAnswer ?? string.Empty)]))
            {
                return Result<AttemptStateDto>.Failure(ExamErrors.RepeatedHeading("selectedAnswer"));
            }
        }

        now = timeProvider.GetUtcNow();
        if (!attempt.CanAcceptAnswers(now))
        {
            return Result<AttemptStateDto>.Failure(ExamErrors.AnswerAfterDeadline());
        }

        attempt.SaveAnswer(command.QuestionId, selectedAnswer, now);

        return Result<AttemptStateDto>.Success(AttemptStateDto.From(attempt, now));
    }
}
