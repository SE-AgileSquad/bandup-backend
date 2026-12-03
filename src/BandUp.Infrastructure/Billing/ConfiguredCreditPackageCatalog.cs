using BandUp.Application.Features.Billing.Purchases;
using BandUp.Domain.Billing;
using BandUp.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.Billing;

public sealed class ConfiguredCreditPackageCatalog(IOptions<CreditPurchaseSettings> options) : ICreditPackageCatalog
{
    public Task<IReadOnlyList<CreditPackage>> ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CreditPurchaseSettings settings = options.Value;
        IReadOnlyList<CreditPackage> packages = !settings.Enabled ? [] : settings.Packages
            .Where(item => item.Enabled)
            .Select(item => CreditPackage.Create(item.Id, item.Name, item.Credits, item.AmountMinor, item.Currency)).ToArray();
        return Task.FromResult(packages);
    }

    public async Task<CreditPackage?> FindAsync(Guid packageId, CancellationToken cancellationToken) =>
        (await ListAsync(cancellationToken)).SingleOrDefault(package => package.Id == packageId);
}
