using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Billing;

namespace BandUp.Application.Features.Billing.Purchases;

/// <summary>Applies server-verified evidence inside the caller's account/order locks and transaction.</summary>
public sealed class PurchasePaymentProcessor(ICreditService credits, TimeProvider timeProvider)
{
    public async Task<Result<PurchaseOrderDto>> ApplyAsync(PurchaseOrder order, VerifiedPayment payment,
        CancellationToken cancellationToken)
    {
        if (payment.OrderId != order.Id || payment.Provider != order.Provider ||
            order.PaymentReference is null || payment.PaymentReference != order.PaymentReference ||
            payment.AmountMinor != order.AmountMinor || payment.Currency != order.Currency ||
            payment.Status is not (PurchasePaymentStatus.Succeeded or PurchasePaymentStatus.Failed or PurchasePaymentStatus.Cancelled))
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.PaymentUnverified());
        }

        DateTimeOffset now = PurchaseClock.Read(timeProvider);
        if (order.EffectivePaymentStatus(now) == PurchasePaymentStatus.Expired)
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.OrderExpired());
        }
        if (order.PaymentStatus != PurchasePaymentStatus.Pending && order.PaymentStatus != payment.Status)
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.OrderClosed());
        }

        order.RecordPaymentOutcome(payment.Provider, payment.PaymentReference, payment.AmountMinor,
            payment.Currency, payment.Status, now);
        if (payment.Status == PurchasePaymentStatus.Succeeded)
        {
            Result fulfilled = await credits.FulfillPurchaseAsync(order, cancellationToken);
            if (fulfilled.IsFailure) { return Result<PurchaseOrderDto>.Failure(fulfilled.Error!); }
        }
        return Result<PurchaseOrderDto>.Success(PurchaseOrderDto.From(order, PurchaseClock.Read(timeProvider)));
    }
}
