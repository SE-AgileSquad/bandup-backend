using BandUp.Application.Common;
using BandUp.Application.Features.Billing.Purchases;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.Billing;

/// <summary>No funds are moved. A deterministic reference survives retries and process restarts.</summary>
public sealed class MockPaymentGateway(
    BandUpDbContext context, IOptions<CreditPurchaseSettings> options,
    IHostEnvironment environment, TimeProvider timeProvider) : IPaymentGateway
{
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
        return order is null ? Result<VerifiedPayment>.Failure(PurchaseErrors.PaymentUnverified())
            : Result<VerifiedPayment>.Success(new(order.Id, order.Provider, order.PaymentReference!,
                order.AmountMinor, order.Currency, order.EffectivePaymentStatus(timeProvider.GetUtcNow())));
    }

    private bool Allowed() => options.Value.Enabled && options.Value.Provider == Provider &&
        CreditPurchaseSettingsValidator.IsMockHost(environment);

    private static string Reference(Guid orderId) => $"mock_{orderId:N}";
}
