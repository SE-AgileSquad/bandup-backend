using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Billing;

namespace BandUp.Application.Features.Billing.Purchases.CreatePurchaseOrder;

public sealed class CreatePurchaseOrderHandler(
    PurchaseUserAccess access,
    ICreditAccountRepository accounts,
    IPurchaseOrderRepository orders,
    ICreditPackageCatalog catalog,
    IPaymentGateway gateway,
    CreditPurchasePolicy policy,
    TimeProvider timeProvider) : ICommandHandler<CreatePurchaseOrderCommand, CreatePurchaseOrderResult>
{
    public async Task<Result<CreatePurchaseOrderResult>> HandleAsync(
        CreatePurchaseOrderCommand command, CancellationToken cancellationToken)
    {
        Result<Guid> user = await access.RequireAsync(cancellationToken);
        if (user.IsFailure) { return Result<CreatePurchaseOrderResult>.Failure(user.Error!); }

        // This existing row serializes creation even when the requested order does not exist yet.
        if (await accounts.FindByUserIdForUpdateAsync(user.Value, cancellationToken) is null)
        {
            return Result<CreatePurchaseOrderResult>.Failure(PurchaseErrors.CreditAccountNotFound());
        }
        user = await access.RequireAsync(cancellationToken);
        if (user.IsFailure) { return Result<CreatePurchaseOrderResult>.Failure(user.Error!); }

        PurchaseOrder? order = await orders.FindByRequestIdAsync(user.Value, command.RequestId, cancellationToken);
        bool replay = order is not null;
        if (order is not null && order.PackageId != command.PackageId)
        {
            return Result<CreatePurchaseOrderResult>.Failure(PurchaseErrors.RequestConflict());
        }

        if (order is null)
        {
            CreditPackage? package = await catalog.FindAsync(command.PackageId, cancellationToken);
            if (package is null) { return Result<CreatePurchaseOrderResult>.Failure(PurchaseErrors.PackageNotFound()); }
            DateTimeOffset createdAt = ReadTime();
            order = PurchaseOrder.Create(user.Value, command.RequestId, package, gateway.Provider, createdAt, policy.ExpiresAt(createdAt));
        }

        DateTimeOffset now = ReadTime();
        if (order.EffectivePaymentStatus(now) != PurchasePaymentStatus.Pending)
        {
            return Completed(order, null, replay, now);
        }
        if (order.Provider != gateway.Provider)
        {
            return Result<CreatePurchaseOrderResult>.Failure(PurchaseErrors.PaymentUnverified());
        }

        Result<PaymentCheckout> started = await gateway.StartCheckoutAsync(new PaymentCheckoutRequest(
            order.Id, order.AmountMinor, order.Currency, order.PackageName, order.ExpiresAt), cancellationToken);
        if (started.IsFailure) { return Result<CreatePurchaseOrderResult>.Failure(started.Error!); }
        PaymentCheckout checkout = started.Value;
        if (checkout.ExpiresAt != order.ExpiresAt || string.IsNullOrWhiteSpace(checkout.PaymentReference) ||
            checkout.PaymentReference.Length > PurchaseOrder.MaxPaymentReferenceLength ||
            checkout.PaymentReference.Any(char.IsControl) || checkout.PaymentReference != checkout.PaymentReference.Trim() ||
            order.PaymentReference is not null && order.PaymentReference != checkout.PaymentReference)
        {
            return Result<CreatePurchaseOrderResult>.Failure(PurchaseErrors.PaymentUnverified());
        }

        now = ReadTime();
        if (now >= order.ExpiresAt)
        {
            return replay ? Completed(order, null, true, now)
                : Result<CreatePurchaseOrderResult>.Failure(PurchaseErrors.OrderExpired());
        }
        order.AttachPayment(checkout.PaymentReference, now);
        if (!replay) { await orders.AddAsync(order, cancellationToken); }
        return Completed(order, new PaymentCheckoutDto(order.Provider, checkout.CheckoutUrl, order.ExpiresAt), replay, now);
    }

    private static Result<CreatePurchaseOrderResult> Completed(
        PurchaseOrder order, PaymentCheckoutDto? checkout, bool replay, DateTimeOffset now) =>
        Result<CreatePurchaseOrderResult>.Success(new(PurchaseOrderDto.From(order, now), checkout, replay));

    private DateTimeOffset ReadTime()
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        // Match PostgreSQL microseconds so the first response and a persisted replay agree exactly.
        return now.AddTicks(-(now.Ticks % 10));
    }
}
