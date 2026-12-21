using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Listening;
using FluentValidation;

namespace BandUp.Application.Features.Listening.Learner;

public sealed record SaveListeningAnswerCommand(Guid AttemptId, Guid AnswerSlotId, Guid? SelectedOptionId, string? Text)
    : ICommand<ListeningAttemptStateDto>;

public sealed class SaveListeningAnswerValidator : AbstractValidator<SaveListeningAnswerCommand>
{
    public SaveListeningAnswerValidator()
    {
        RuleFor(command => command.AttemptId).NotEmpty().OverridePropertyName("attemptId");
        RuleFor(command => command.AnswerSlotId).NotEmpty().OverridePropertyName("answerSlotId");
        RuleFor(command => command.SelectedOptionId).Must(id => id != Guid.Empty)
            .WithMessage("An option ID must be a non-empty UUID.").OverridePropertyName("selectedOptionId");
        RuleFor(command => command.Text).MaximumLength(ListeningAttempt.MaxAnswerLength)
            .Must((command, text) => command.SelectedOptionId is null || text is null)
            .WithMessage("Submit an option or a text answer, or null for both to clear the answer.")
            .OverridePropertyName("text");
    }
}

public sealed class SaveListeningAnswerHandler(
    ICurrentUser currentUser, TimeProvider clock,
    IListeningAttemptStore? attempts = null, IListeningContentReader? content = null)
    : ICommandHandler<SaveListeningAnswerCommand, ListeningAttemptStateDto>
{
    public async Task<Result<ListeningAttemptStateDto>> HandleAsync(
        SaveListeningAnswerCommand command, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.Unauthorized());
        }
        if (attempts is null || content is null)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptsUnavailable());
        }

        var attempt = await attempts.GetOwnedForUpdateAsync(userId, command.AttemptId, cancellationToken);
        if (attempt is null || attempt.UserId != userId)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptNotFound());
        }
        if (attempt.Status == ListeningAttemptStatus.Ready)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptNotStarted());
        }
        if (attempt.Status == ListeningAttemptStatus.Submitted)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptClosed());
        }
        if (!attempt.CanAcceptAnswers(clock.GetUtcNow()))
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptExpired());
        }

        var recording = await content.GetVersionAsync(attempt.RecordingVersionId, cancellationToken);
        if (recording is null || !ListeningAttemptContent.Matches(recording, attempt))
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.ContentUnavailable());
        }
        var question = recording.Questions.SingleOrDefault(question => question.AnswerSlotId == command.AnswerSlotId);
        if (question is null)
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.InvalidAnswer("answerSlotId", "This answer slot does not belong to the attempt."));
        }

        Error? invalid = CheckAnswer(command, question);
        if (invalid is not null)
        {
            return Result<ListeningAttemptStateDto>.Failure(invalid);
        }

        // Content lookup may take time, so check the server clock again before mutating the locked attempt.
        DateTimeOffset now = clock.GetUtcNow();
        if (!attempt.CanAcceptAnswers(now))
        {
            return Result<ListeningAttemptStateDto>.Failure(ListeningErrors.AttemptExpired());
        }
        attempt.SaveAnswer(command.AnswerSlotId, command.SelectedOptionId, command.Text, now);
        return Result<ListeningAttemptStateDto>.Success(ListeningAttemptStateDto.From(attempt, recording, now));
    }

    private static Error? CheckAnswer(SaveListeningAnswerCommand command, ListeningQuestionDefinition question)
    {
        if (command.SelectedOptionId == Guid.Empty || command.Text?.Length > ListeningAttempt.MaxAnswerLength ||
            (command.SelectedOptionId is not null && command.Text is not null))
        {
            return ListeningErrors.InvalidAnswer("answer", "The answer has an invalid shape.");
        }

        return question.Type switch
        {
            ListeningQuestionType.SingleChoice when command.Text is not null =>
                ListeningErrors.InvalidAnswer("text", "A single-choice question accepts an option ID."),
            ListeningQuestionType.SingleChoice when command.SelectedOptionId is { } optionId &&
                question.Options.All(option => option.Id != optionId) =>
                ListeningErrors.InvalidAnswer("selectedOptionId", "This option does not belong to the question."),
            ListeningQuestionType.SentenceCompletion when command.SelectedOptionId is not null =>
                ListeningErrors.InvalidAnswer("selectedOptionId", "A Sentence Completion question accepts text."),
            ListeningQuestionType.SingleChoice or ListeningQuestionType.SentenceCompletion => null,
            _ => ListeningErrors.ContentUnavailable(),
        };
    }
}
