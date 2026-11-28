using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases;

public static class PurchaseErrors
{
    public static Error PackageNotFound() =>
        new("CREDIT_PACKAGE_NOT_FOUND", "The credit package is not available.", ErrorType.NotFound);

    // The same result conceals orders belonging to other users.
    public static Error OrderNotFound() =>
        new("PURCHASE_ORDER_NOT_FOUND", "The purchase order does not exist.", ErrorType.NotFound);

    public static Error RequestConflict() => new(
        "PURCHASE_REQUEST_CONFLICT", "The request ID was already used for a different purchase.", ErrorType.Conflict);

    public static Error OrderExpired() =>
        new("PURCHASE_ORDER_EXPIRED", "The purchase payment deadline has passed.", ErrorType.Conflict);

    public static Error OrderClosed() =>
        new("PURCHASE_ORDER_CLOSED", "The purchase already has a different payment outcome.", ErrorType.Conflict);

    public static Error PaymentUnverified() => new(
        "PAYMENT_VERIFICATION_FAILED", "Payment could not be verified for this purchase.", ErrorType.Unprocessable);

    public static Error GatewayUnavailable() => new(
        "PAYMENT_GATEWAY_UNAVAILABLE", "Payment processing is temporarily unavailable.", ErrorType.Unavailable);

    public static Error CreditAccountNotFound() => new(
        "CREDIT_ACCOUNT_NOT_FOUND", "The user has no credit account.", ErrorType.Conflict);

    public static Error CreditBalanceLimit() => new(
        "CREDIT_BALANCE_LIMIT", "This purchase would exceed the supported credit balance.", ErrorType.Conflict);
}
