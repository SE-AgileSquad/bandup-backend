using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Billing.Purchases.CompleteMockPayment;

/// <summary>Development-only simulation input; real provider evidence uses IPaymentGateway.</summary>
public sealed record CompleteMockPaymentCommand(Guid OrderId, MockPaymentOutcome? Outcome) : ICommand<PurchaseOrderDto>;
