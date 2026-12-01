using BandUp.Application.Common;

namespace BandUp.Application.Features.Billing.Purchases;

/// <summary>Stages a simulated result for verification in the current request; it moves no funds.</summary>
public interface IMockPaymentSimulator
{
    Task<Result> StageAsync(PaymentVerificationRequest request, MockPaymentOutcome outcome,
        CancellationToken cancellationToken);
}
