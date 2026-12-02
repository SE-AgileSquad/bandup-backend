using FluentValidation;

namespace BandUp.Application.Features.Billing.Purchases.CompleteMockPayment;

public sealed class CompleteMockPaymentValidator : AbstractValidator<CompleteMockPaymentCommand>
{
    public CompleteMockPaymentValidator()
    {
        RuleFor(command => command.OrderId).NotEmpty().OverridePropertyName("orderId");
        RuleFor(command => command.Outcome).Cascade(CascadeMode.Stop).NotNull()
            .Must(outcome => outcome.HasValue && Enum.IsDefined(outcome.Value))
            .WithMessage("Choose Succeeded, Failed or Cancelled.")
            .OverridePropertyName("outcome");
    }
}
