using BandUp.Application.Common;
using BandUp.Domain.Billing;

namespace BandUp.Application.Features.Billing.Purchases;

public sealed record PaymentCheckoutRequest(
    Guid OrderId, long AmountMinor, string Currency, string Description, DateTimeOffset ExpiresAt);

public sealed record PaymentCheckout(string PaymentReference, Uri? CheckoutUrl, DateTimeOffset ExpiresAt);

public sealed record PaymentVerificationRequest(Guid OrderId, string PaymentReference);

/// <summary>Provider evidence obtained by the server, never a request bound from client JSON.</summary>
public sealed record VerifiedPayment(
    Guid OrderId, string Provider, string PaymentReference,
    long AmountMinor, string Currency, PurchasePaymentStatus Status);

public interface IPaymentGateway
{
    string Provider { get; }

    /// <summary>
    /// Use OrderId as the provider idempotency identity. Repeated calls must recover the same
    /// checkout. External side effects are not rolled back with the database transaction.
    /// </summary>
    Task<Result<PaymentCheckout>> StartCheckoutAsync(PaymentCheckoutRequest request, CancellationToken cancellationToken);

    /// <summary>Confirm the stored payment identity with the provider before applying an outcome.</summary>
    Task<Result<VerifiedPayment>> VerifyAsync(PaymentVerificationRequest request, CancellationToken cancellationToken);
}
