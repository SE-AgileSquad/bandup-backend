using BandUp.Domain.Billing;

namespace BandUp.Application.Features.Billing.Purchases;

/// <summary>The active server-owned offers. A disabled offer cannot create a new purchase.</summary>
public interface ICreditPackageCatalog
{
    Task<IReadOnlyList<CreditPackage>> ListAsync(CancellationToken cancellationToken);
    Task<CreditPackage?> FindAsync(Guid packageId, CancellationToken cancellationToken);
}
