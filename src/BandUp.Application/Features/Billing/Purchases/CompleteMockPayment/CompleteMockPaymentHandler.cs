using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Billing;

namespace BandUp.Application.Features.Billing.Purchases.CompleteMockPayment;

public sealed class CompleteMockPaymentHandler(
    PurchaseUserAccess access, ICreditAccountRepository accounts, IPurchaseOrderRepository orders,
    IMockPaymentSimulator simulator, IPaymentGateway gateway, PurchasePaymentProcessor processor,
    TimeProvider timeProvider) : ICommandHandler<CompleteMockPaymentCommand, PurchaseOrderDto>
{
    public async Task<Result<PurchaseOrderDto>> HandleAsync(CompleteMockPaymentCommand command,
        CancellationToken cancellationToken)
    {
        Result<Guid> user = await access.RequireAsync(cancellationToken);
        if (user.IsFailure) { return Result<PurchaseOrderDto>.Failure(user.Error!); }

        // Every purchase command takes the account lock first, including different orders for one owner.
        if (await accounts.FindByUserIdForUpdateAsync(user.Value, cancellationToken) is null)
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.CreditAccountNotFound());
        }
        user = await access.RequireAsync(cancellationToken);
        if (user.IsFailure) { return Result<PurchaseOrderDto>.Failure(user.Error!); }
        PurchaseOrder? order = await orders.FindForUpdateAsync(user.Value, command.OrderId, cancellationToken);
        if (order is null) { return Result<PurchaseOrderDto>.Failure(PurchaseErrors.OrderNotFound()); }
        if (order.EffectivePaymentStatus(PurchaseClock.Read(timeProvider)) == PurchasePaymentStatus.Expired)
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.OrderExpired());
        }
        if (order.Provider != gateway.Provider || order.PaymentReference is null)
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.PaymentUnverified());
        }

        // The validation pipeline guarantees an explicit, defined outcome.
        PurchasePaymentStatus expected = command.Outcome!.Value switch
        {
            MockPaymentOutcome.Succeeded => PurchasePaymentStatus.Succeeded,
            MockPaymentOutcome.Failed => PurchasePaymentStatus.Failed,
            MockPaymentOutcome.Cancelled => PurchasePaymentStatus.Cancelled,
            _ => throw new InvalidOperationException("The mock payment outcome was not validated."),
        };
        if (order.PaymentStatus != PurchasePaymentStatus.Pending && order.PaymentStatus != expected)
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.OrderClosed());
        }

        PaymentVerificationRequest verification = new(order.Id, order.PaymentReference);
        Result staged = await simulator.StageAsync(verification, command.Outcome.Value, cancellationToken);
        if (staged.IsFailure) { return Result<PurchaseOrderDto>.Failure(staged.Error!); }
        Result<VerifiedPayment> verified = await gateway.VerifyAsync(verification, cancellationToken);
        if (verified.IsFailure) { return Result<PurchaseOrderDto>.Failure(verified.Error!); }
        if (order.EffectivePaymentStatus(PurchaseClock.Read(timeProvider)) == PurchasePaymentStatus.Expired)
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.OrderExpired());
        }
        if (verified.Value.Status != expected)
        {
            return Result<PurchaseOrderDto>.Failure(PurchaseErrors.PaymentUnverified());
        }
        return await processor.ApplyAsync(order, verified.Value, cancellationToken);
    }
}
