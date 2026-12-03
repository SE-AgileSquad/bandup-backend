using FluentValidation;

namespace BandUp.Application.Features.Vocabulary.RecordVocabularyReview;

public sealed class RecordVocabularyReviewValidator : AbstractValidator<RecordVocabularyReviewCommand>
{
    public RecordVocabularyReviewValidator()
    {
        RuleFor(command => command.IsCorrect).NotNull().OverridePropertyName("isCorrect");
        RuleFor(command => command.IdempotencyKey)
            .Must(key => key is null || !string.IsNullOrWhiteSpace(key) && key.Length <= 100)
            .WithMessage("Use a single nonblank Idempotency-Key up to 100 characters, or omit the header.")
            .OverridePropertyName("Idempotency-Key");
    }
}
