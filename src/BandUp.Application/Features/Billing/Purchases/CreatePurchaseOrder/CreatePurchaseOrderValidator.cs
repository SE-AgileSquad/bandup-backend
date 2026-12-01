using FluentValidation;

namespace BandUp.Application.Features.Billing.Purchases.CreatePurchaseOrder;

public sealed class CreatePurchaseOrderValidator : AbstractValidator<CreatePurchaseOrderCommand>
{
    public CreatePurchaseOrderValidator()
    {
        RuleFor(command => command.PackageId).NotEmpty().OverridePropertyName("packageId");
        RuleFor(command => command.RequestId).NotEmpty().OverridePropertyName("requestId");
    }
}
