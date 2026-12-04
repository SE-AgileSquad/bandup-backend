using BandUp.Domain.Vocabulary;
using FluentValidation;

namespace BandUp.Application.Features.Vocabulary.SaveVocabCard;

public sealed class SaveVocabCardValidator : AbstractValidator<SaveVocabCardCommand>
{
    public SaveVocabCardValidator()
    {
        RuleFor(command => command.Word).NotEmpty().MaximumLength(200)
            .Must(HasNoNullCharacter).WithMessage("The word must not contain a null character.")
            .OverridePropertyName("word");
        RuleFor(command => command.ContextSentence).NotEmpty().MaximumLength(4000)
            .Must(HasNoNullCharacter).WithMessage("The context sentence must not contain a null character.")
            .OverridePropertyName("contextSentence");
        RuleFor(command => command.Meaning).MaximumLength(VocabCard.MaxMeaningLength)
            .Must(HasNoNullCharacter).WithMessage("The meaning must not contain a null character.")
            .OverridePropertyName("meaning");
        RuleFor(command => command.SourceQuestionId).NotEqual(Guid.Empty).OverridePropertyName("sourceQuestionId");
    }

    private static bool HasNoNullCharacter(string? value) => value?.Contains('\0') != true;
}
