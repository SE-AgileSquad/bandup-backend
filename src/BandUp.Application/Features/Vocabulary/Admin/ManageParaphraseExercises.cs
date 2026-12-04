using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Common;
using BandUp.Domain.Vocabulary;
using FluentValidation;

namespace BandUp.Application.Features.Vocabulary.Admin;

public sealed record CreateParaphraseExerciseCommand(ParaphraseExerciseInput Input) : ICommand<Guid>;
public sealed record EditParaphraseExerciseCommand(Guid Id, ParaphraseExerciseInput Input) : ICommand<bool>;
public sealed record ApproveParaphraseExerciseCommand(Guid Id, bool ReviewConfirmed) : ICommand<bool>;
public sealed record WithdrawParaphraseExerciseCommand(Guid Id) : ICommand<bool>;

public sealed class ParaphraseExerciseInputValidator : AbstractValidator<ParaphraseExerciseInput>
{
    public ParaphraseExerciseInputValidator()
    {
        RuleFor(input => input.SourceSentence).Must(IsSentence).WithMessage("Supply a nonblank source sentence up to 1000 characters.")
            .OverridePropertyName("sourceSentence");
        RuleFor(input => input.EquivalentSentence).Must(IsSentence).WithMessage("Supply a nonblank equivalent sentence up to 1000 characters.")
            .OverridePropertyName("equivalentSentence");
        RuleFor(input => input.DistractorOne).Must(IsSentence).WithMessage("Supply a nonblank first distractor up to 1000 characters.")
            .OverridePropertyName("distractorOne");
        RuleFor(input => input.DistractorTwo).Must(IsSentence).WithMessage("Supply a nonblank second distractor up to 1000 characters.")
            .OverridePropertyName("distractorTwo");
        RuleFor(input => input.ExerciseExplanation)
            .Must(text => ParaphrasePair.IsValidExerciseText(text, ParaphrasePair.MaxExerciseExplanationLength))
            .WithMessage("Supply a nonblank educational explanation up to 4000 characters.")
            .OverridePropertyName("exerciseExplanation");
        RuleFor(input => input.QuestionId).NotEqual(Guid.Empty).OverridePropertyName("questionId");
        RuleFor(input => input.LessonId).NotEqual(Guid.Empty).OverridePropertyName("lessonId");
        RuleFor(input => input)
            .Must(input => ParaphrasePair.HasDistinctOptions(
                input.EquivalentSentence, input.DistractorOne, input.DistractorTwo))
            .WithMessage("The three exercise options must be distinct.")
            .OverridePropertyName("options");
    }

    private static bool IsSentence(string? value) =>
        ParaphrasePair.IsValidExerciseText(value, ParaphrasePair.MaxExerciseSentenceLength);
}

public sealed class CreateParaphraseExerciseValidator : AbstractValidator<CreateParaphraseExerciseCommand>
{
    public CreateParaphraseExerciseValidator() =>
        RuleFor(command => command.Input).SetValidator(new ParaphraseExerciseInputValidator()).OverridePropertyName("");
}

public sealed class EditParaphraseExerciseValidator : AbstractValidator<EditParaphraseExerciseCommand>
{
    public EditParaphraseExerciseValidator() =>
        RuleFor(command => command.Input).SetValidator(new ParaphraseExerciseInputValidator()).OverridePropertyName("");
}

public sealed class ManageParaphraseExercisesHandler(
    IAdminParaphraseExerciseStore store, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<CreateParaphraseExerciseCommand, Guid>,
      ICommandHandler<EditParaphraseExerciseCommand, bool>,
      ICommandHandler<ApproveParaphraseExerciseCommand, bool>,
      ICommandHandler<WithdrawParaphraseExerciseCommand, bool>
{
    public async Task<Result<Guid>> HandleAsync(CreateParaphraseExerciseCommand command, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } creator || creator == Guid.Empty)
        {
            return Result<Guid>.Failure(Error.Unauthorized("Sign in to manage paraphrase exercises."));
        }

        ParaphraseExerciseInput input = command.Input;
        var errors = await AssociationErrorsAsync(input.QuestionId, input.LessonId, false, cancellationToken);
        if (errors.Count != 0)
        {
            return Result<Guid>.Failure(Error.Validation(errors));
        }

        ParaphrasePair pair = ParaphrasePair.CreateExerciseDraft(creator, input.SourceSentence,
            input.EquivalentSentence, input.DistractorOne, input.DistractorTwo, input.ExerciseExplanation,
            input.QuestionId, input.LessonId);
        store.Add(pair);
        return Result<Guid>.Success(pair.Id);
    }

    public async Task<Result<bool>> HandleAsync(EditParaphraseExerciseCommand command, CancellationToken cancellationToken)
    {
        ParaphrasePair? pair = await store.LoadForUpdateAsync(command.Id, cancellationToken);
        if (pair is null)
        {
            return NotFound();
        }

        if (pair.Status != ParaphrasePairStatus.Draft)
        {
            return Result<bool>.Failure(Error.Conflict("Only draft exercises can be edited. Create a new draft for a replacement."));
        }

        ParaphraseExerciseInput input = command.Input;
        var errors = await AssociationErrorsAsync(input.QuestionId, input.LessonId, false, cancellationToken);
        if (errors.Count != 0)
        {
            return Result<bool>.Failure(Error.Validation(errors));
        }

        pair.EditExercise(input.SourceSentence, input.EquivalentSentence, input.DistractorOne, input.DistractorTwo,
            input.ExerciseExplanation, input.QuestionId, input.LessonId);
        return Result<bool>.Success(true);
    }

    public async Task<Result<bool>> HandleAsync(ApproveParaphraseExerciseCommand command, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } reviewer || reviewer == Guid.Empty)
        {
            return Result<bool>.Failure(Error.Unauthorized("Sign in to manage paraphrase exercises."));
        }

        ParaphrasePair? pair = await store.LoadForUpdateAsync(command.Id, cancellationToken);
        if (pair is null)
        {
            return NotFound();
        }

        var errors = await AssociationErrorsAsync(pair.QuestionId, pair.LessonId, true, cancellationToken);
        if (!command.ReviewConfirmed)
        {
            errors["reviewConfirmed"] = ["Confirm that a person checked the equivalent, distractors and explanation."];
        }

        if (!pair.HasExerciseContent)
        {
            errors["exerciseContent"] = ["Add all exercise fields before approval."];
        }

        if (errors.Count != 0)
        {
            return Result<bool>.Failure(Error.Conflict("Exercise approval is blocked.") with { ValidationErrors = errors });
        }

        try
        {
            pair.ApproveExercise(reviewer, clock.GetUtcNow());
            return Result<bool>.Success(true);
        }
        catch (DomainException exception)
        {
            return Result<bool>.Failure(Error.Conflict(exception.Message));
        }
    }

    public async Task<Result<bool>> HandleAsync(WithdrawParaphraseExerciseCommand command, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } actor || actor == Guid.Empty)
        {
            return Result<bool>.Failure(Error.Unauthorized("Sign in to manage paraphrase exercises."));
        }

        ParaphrasePair? pair = await store.LoadForUpdateAsync(command.Id, cancellationToken);
        if (pair is null)
        {
            return NotFound();
        }

        try
        {
            pair.WithdrawExercise(actor, clock.GetUtcNow());
            return Result<bool>.Success(true);
        }
        catch (DomainException exception)
        {
            return Result<bool>.Failure(Error.Conflict(exception.Message));
        }
    }

    private async Task<Dictionary<string, string[]>> AssociationErrorsAsync(
        Guid? questionId, Guid? lessonId, bool requirePublished, CancellationToken cancellationToken)
    {
        ParaphraseExerciseLinks links = await store.LockLinksAsync(questionId, lessonId, cancellationToken);
        Dictionary<string, string[]> errors = [];
        if (questionId.HasValue && (links.QuestionPublished is null || requirePublished && links.QuestionPublished != true))
        {
            errors["questionId"] = [requirePublished ? "The linked question and its passage must be published."
                : "Select an existing question."];
        }

        if (lessonId.HasValue && (links.LessonPublished is null || requirePublished && links.LessonPublished != true))
        {
            errors["lessonId"] = [requirePublished ? "The linked lesson must be published." : "Select an existing lesson."];
        }

        return errors;
    }

    private static Result<bool> NotFound() => Result<bool>.Failure(Error.NotFound("The paraphrase pair was not found."));
}
