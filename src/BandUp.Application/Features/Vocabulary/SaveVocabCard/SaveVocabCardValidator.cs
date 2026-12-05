using FluentValidation;
namespace BandUp.Application.Features.Vocabulary.SaveVocabCard;
public sealed class SaveVocabCardValidator : AbstractValidator<SaveVocabCardCommand>
{
    public SaveVocabCardValidator()
    {
        RuleFor(command => command.VocabularyId).NotEmpty().OverridePropertyName("vocabularyId");
        RuleFor(command => command.SourceQuestionId).NotEqual(Guid.Empty).OverridePropertyName("sourceQuestionId");
    }
}
