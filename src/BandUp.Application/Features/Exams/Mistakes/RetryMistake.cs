using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Learning;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using FluentValidation;

namespace BandUp.Application.Features.Exams.Mistakes;

public sealed record RetryMistakeCommand(Guid AttemptId, Guid QuestionId, string SelectedAnswer, string IdempotencyKey)
    : ICommand<MistakeRetryResult>;

public sealed class RetryMistakeValidator : AbstractValidator<RetryMistakeCommand>
{
    public RetryMistakeValidator()
    {
        RuleFor(command => command.SelectedAnswer).Cascade(CascadeMode.Stop)
            .NotEmpty().MaximumLength(Attempt.MaxAnswerLength)
            .Must(answer => !answer.Contains('\0')).WithMessage("The answer must not contain a null character.")
            .OverridePropertyName("selectedAnswer");
        RuleFor(command => command.IdempotencyKey).NotEmpty().MaximumLength(MistakeRetry.MaxIdempotencyKeyLength)
            .OverridePropertyName("Idempotency-Key");
    }
}

public sealed class RetryMistakeHandler(
    ICurrentUser currentUser, IMistakeStore store, ILessonQueries lessons, IUnitOfWork unitOfWork, TimeProvider clock)
    : ICommandHandler<RetryMistakeCommand, MistakeRetryResult>
{
    public async Task<Result<MistakeRetryResult>> HandleAsync(
        RetryMistakeCommand command, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } owner || owner == Guid.Empty)
        {
            return Result<MistakeRetryResult>.Failure(Error.Unauthorized("Sign in to practice your mistakes."));
        }

        MistakeRetryKey? key = await store.FindKeyAsync(owner, command.AttemptId, command.QuestionId, cancellationToken);
        if (key is null)
        {
            return Result<MistakeRetryResult>.Failure(Error.NotFound("The mistake was not found."));
        }

        string selectedAnswer = command.SelectedAnswer;
        if (key.Scoring.Type.UsesOptionId())
        {
            if (QuestionOption.Find(key.Scoring.Options, selectedAnswer) is not { } option)
            {
                return Result<MistakeRetryResult>.Failure(ExamErrors.InvalidSelectedOption());
            }

            selectedAnswer = option.Id.ToString("D");
        }

        await store.LockRetryAsync(command.AttemptId, command.QuestionId, cancellationToken);
        MistakeRetry? retry = await store.FindRetryAsync(
            command.AttemptId, command.QuestionId, command.IdempotencyKey, cancellationToken);
        DateTimeOffset now = clock.GetUtcNow();
        if (retry is null)
        {
            retry = MistakeRetry.Grade(command.AttemptId, key.Scoring, selectedAnswer, command.IdempotencyKey, now);
            store.Add(retry);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        else if (!retry.MatchesAnswer(selectedAnswer))
        {
            return Result<MistakeRetryResult>.Failure(Error.Conflict(
                "This idempotency key was already used with a different answer for this mistake."));
        }

        MistakePracticeProgress progress = await store.ReadProgressAsync(
            owner, command.AttemptId, command.QuestionId, cancellationToken);
        ReadingErrorPattern? pattern = ReadingErrorClassifier.Classify(
            key.Scoring.Type, key.Scoring.CorrectAnswer, retry.SelectedAnswer, retry.IsCorrect, key.Scoring.Settings?.WordLimit);
        var correctOption = key.Scoring.CorrectOption;
        var outcome = new MistakeRetryOutcome(retry.Id, retry.AttemptId, retry.QuestionId, retry.SelectedAnswer,
            retry.IsCorrect, retry.RetriedAt, correctOption?.Text ?? key.Scoring.CorrectAnswer, key.Explanation, key.EvidenceSentence,
            key.UnspecifiedPart, pattern) { CorrectOptionId = correctOption?.Id };

        Guid? lessonId = null;
        LessonRecommendationDto? recommendation = null;
        if (!retry.IsCorrect)
        {
            IReadOnlyList<LessonDashboardMappingDto> mappings = await lessons.GetQuestionRecommendationMappingsAsync(
                owner, now, [command.QuestionId], cancellationToken);
            (lessonId, recommendation) = LessonRecommendationPolicy.ForMistake(
                key.Scoring.Type, pattern, retry.RetriedAt, mappings, command.QuestionId);
        }

        return Result<MistakeRetryResult>.Success(new(outcome, progress, lessonId, recommendation));
    }
}
