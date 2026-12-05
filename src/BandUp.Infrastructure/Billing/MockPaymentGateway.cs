using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Domain.Billing;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.Billing;

/// <summary>No funds are moved. A deterministic reference survives retries and process restarts.</summary>
public sealed class MockPaymentGateway(
    BandUpDbContext context, IOptions<CreditPurchaseSettings> options,
    IHostEnvironment environment, TimeProvider timeProvider) : IPaymentGateway, IMockPaymentSimulator
{
    private (Guid OrderId, string Reference, PurchasePaymentStatus Status)? _simulation;

    public string Provider => CreditPurchaseSettings.MockProvider;

    public Task<Result<PaymentCheckout>> StartCheckoutAsync(PaymentCheckoutRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Allowed()) { return Task.FromResult(Result<PaymentCheckout>.Failure(PurchaseErrors.GatewayUnavailable())); }
        if (request.OrderId == Guid.Empty || request.AmountMinor <= 0 || request.Currency != "USD" ||
            request.ExpiresAt.Offset != TimeSpan.Zero || request.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return Task.FromResult(Result<PaymentCheckout>.Failure(PurchaseErrors.PaymentUnverified()));
        }
        return Task.FromResult(Result<PaymentCheckout>.Success(new(Reference(request.OrderId), null, request.ExpiresAt)));
    }

    public async Task<Result<VerifiedPayment>> VerifyAsync(PaymentVerificationRequest request, CancellationToken cancellationToken)
    {
        if (!Allowed()) { return Result<VerifiedPayment>.Failure(PurchaseErrors.GatewayUnavailable()); }
        if (request.PaymentReference != Reference(request.OrderId))
        {
            return Result<VerifiedPayment>.Failure(PurchaseErrors.PaymentUnverified());
        }
        var order = await context.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(
            candidate => candidate.Id == request.OrderId && candidate.Provider == Provider &&
                candidate.PaymentReference == request.PaymentReference, cancellationToken);
        if (order is null) { return Result<VerifiedPayment>.Failure(PurchaseErrors.PaymentUnverified()); }
        PurchasePaymentStatus status = order.EffectivePaymentStatus(timeProvider.GetUtcNow());
        if (status == PurchasePaymentStatus.Pending && _simulation is { } simulation &&
            simulation.OrderId == order.Id && simulation.Reference == request.PaymentReference)
        {
            status = simulation.Status;
        }
        return Result<VerifiedPayment>.Success(new(order.Id, order.Provider, order.PaymentReference!,
            order.AmountMinor, order.Currency, status));
    }

    public async Task<Result> StageAsync(PaymentVerificationRequest request, MockPaymentOutcome outcome,
        CancellationToken cancellationToken)
    {
        _simulation = null;
        if (!Allowed()) { return Result.Failure(PurchaseErrors.GatewayUnavailable()); }
        if (!Enum.IsDefined(outcome) || request.PaymentReference != Reference(request.OrderId))
        {
            return Result.Failure(PurchaseErrors.PaymentUnverified());
        }
        var order = await context.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(
            candidate => candidate.Id == request.OrderId && candidate.Provider == Provider &&
                candidate.PaymentReference == request.PaymentReference, cancellationToken);
        if (order is null) { return Result.Failure(PurchaseErrors.PaymentUnverified()); }
        PurchasePaymentStatus status = outcome switch
        {
            MockPaymentOutcome.Succeeded => PurchasePaymentStatus.Succeeded,
            MockPaymentOutcome.Failed => PurchasePaymentStatus.Failed,
            MockPaymentOutcome.Cancelled => PurchasePaymentStatus.Cancelled,
            _ => throw new InvalidOperationException("Unsupported simulation outcome."),
        };
        if (order.EffectivePaymentStatus(timeProvider.GetUtcNow()) == PurchasePaymentStatus.Expired)
        {
            return Result.Failure(PurchaseErrors.OrderExpired());
        }
        if (order.PaymentStatus != PurchasePaymentStatus.Pending && order.PaymentStatus != status)
        {
            return Result.Failure(PurchaseErrors.OrderClosed());
        }
        // Only this scope can verify this choice. The command transaction persists the resulting
        // payment, balance, ledger and fulfillment together; rollback leaves no simulated side effect.
        _simulation = (order.Id, request.PaymentReference, status);
        return Result.Success();
    }

    private bool Allowed() => options.Value.Enabled && options.Value.Provider == Provider &&
        CreditPurchaseSettingsValidator.IsMockAllowed(environment, options.Value);

    private static string Reference(Guid orderId) => $"mock_{orderId:N}";
}
