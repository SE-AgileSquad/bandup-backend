using FluentValidation;

namespace BandUp.Application.Features.Content.Admin.CreateQuestion;

public sealed class CreateQuestionValidator : AbstractValidator<CreateQuestionCommand>
{
    public CreateQuestionValidator()
    {
        RuleFor(command => command.Input.Type)
            .Must(type => type.HasValue && Enum.IsDefined(type.Value))
            .WithMessage("A supported question type is required.")
            .OverridePropertyName("type");
        RuleFor(command => command.Input.LessonId).NotEqual(Guid.Empty).OverridePropertyName("lessonId");
        RuleFor(command => command.Input.Prompt).NotEmpty().OverridePropertyName("prompt");
        RuleForEach(command => command.Input.VocabularyIds).NotEqual(Guid.Empty).OverridePropertyName("vocabularyIds");
        RuleFor(command => command.Input.VocabularyIds)
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Length)
            .WithMessage("Vocabulary IDs must not contain duplicates.").OverridePropertyName("vocabularyIds");
        RuleForEach(command => command.Input.AcceptedVariants).NotEmpty().OverridePropertyName("acceptedVariants");
    }
}
