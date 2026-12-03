using FluentValidation;

namespace BandUp.Application.Features.Vocabulary.SaveVocabCard;

public sealed class SaveVocabCardValidator : AbstractValidator<SaveVocabCardCommand>
{
    public SaveVocabCardValidator()
    {
        When(command => command.SourceParaphrasePairId is null, () =>
        {
            RuleFor(command => command.Word).NotEmpty().OverridePropertyName("word");
            RuleFor(command => command.ContextSentence).NotEmpty().OverridePropertyName("contextSentence");
        });
        RuleFor(command => command.SourceQuestionId).NotEqual(Guid.Empty).OverridePropertyName("sourceQuestionId");
        RuleFor(command => command.SourceParaphrasePairId).NotEqual(Guid.Empty).OverridePropertyName("sourceParaphrasePairId");
    }
}
