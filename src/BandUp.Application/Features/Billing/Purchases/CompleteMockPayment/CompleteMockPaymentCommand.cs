using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Billing.Purchases.CompleteMockPayment;

/// <summary>Simulates a payment result for the project's mock checkout.</summary>
public sealed record CompleteMockPaymentCommand(Guid OrderId, MockPaymentOutcome? Outcome) : ICommand<PurchaseOrderDto>;
