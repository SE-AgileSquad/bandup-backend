using BandUp.Domain.Billing;

namespace BandUp.Application.Features.Billing.Purchases;

public sealed record CreditPackageDto(Guid Id, string Name, int Credits, long AmountMinor, string Currency)
{
    public static CreditPackageDto From(CreditPackage package) =>
        new(package.Id, package.Name, package.Credits, package.AmountMinor, package.Currency);
}

// User identity, prices, credits, provider references and return URLs are server-owned.
public sealed record CreatePurchaseOrderRequest(Guid PackageId, Guid RequestId);

public enum MockPaymentOutcome { Succeeded, Failed, Cancelled }

// Nullable prevents an omitted outcome from becoming a successful payment through enum defaulting.
public sealed record CompleteMockPaymentRequest(MockPaymentOutcome? Outcome);

public sealed record PurchaseOrderDto(
    Guid Id,
    Guid RequestId,
    Guid PackageId,
    string PackageName,
    int Credits,
    long AmountMinor,
    string Currency,
    string Provider,
    PurchasePaymentStatus PaymentStatus,
    bool IsFulfilled,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? PaymentResolvedAt,
    DateTimeOffset? FulfilledAt)
{
    public static PurchaseOrderDto From(PurchaseOrder order, DateTimeOffset now) => new(
        order.Id, order.RequestId, order.PackageId, order.PackageName, order.Credits,
        order.AmountMinor, order.Currency, order.Provider, order.EffectivePaymentStatus(now),
        order.IsFulfilled, order.CreatedAt, order.ExpiresAt, order.PaymentResolvedAt, order.FulfilledAt);
}

/// <summary>Mock has no hosted page; its completion operation is documented separately.</summary>
public sealed record PaymentCheckoutDto(string Provider, Uri? CheckoutUrl, DateTimeOffset ExpiresAt);

public sealed record CreatePurchaseOrderResult(PurchaseOrderDto Order, PaymentCheckoutDto? Checkout, bool IsReplay);

public sealed record CreditBalanceDto(int Balance);

public sealed record CreditTransactionDto(
    Guid Id, int Delta, string Reason, Guid? ReferenceId, DateTimeOffset CreatedAt);
