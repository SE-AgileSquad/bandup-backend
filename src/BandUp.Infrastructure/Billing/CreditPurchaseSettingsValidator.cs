using BandUp.Application.Features.Billing.Purchases;
using BandUp.Domain.Billing;
using BandUp.Domain.Common;
using BandUp.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BandUp.Infrastructure.Billing;

public sealed class CreditPurchaseSettingsValidator(IHostEnvironment? environment = null)
    : IValidateOptions<CreditPurchaseSettings>
{
    public ValidateOptionsResult Validate(string? name, CreditPurchaseSettings settings)
    {
        if (!settings.Enabled) { return ValidateOptionsResult.Success; }
        List<string> errors = [];
        if (!IsMockAllowed(environment, settings))
        {
            errors.Add("CreditPurchases:Enabled with Mock requires Development/Testing or the explicit AllowMockInProduction opt-in.");
        }
        if (!string.Equals(settings.Provider, CreditPurchaseSettings.MockProvider, StringComparison.Ordinal))
        {
            errors.Add("CreditPurchases:Provider must be Mock.");
        }
        if (settings.OrderLifetimeMinutes is < CreditPurchasePolicy.MinimumOrderLifetimeMinutes or > CreditPurchasePolicy.MaximumOrderLifetimeMinutes)
        {
            errors.Add("CreditPurchases:OrderLifetimeMinutes must be between 1 and 60.");
        }
        if (settings.Packages is null || settings.Packages.Count > 100)
        {
            errors.Add("CreditPurchases:Packages must contain at most 100 offers.");
        }
        else
        {
            HashSet<Guid> ids = [];
            foreach (CreditPackageSettings? package in settings.Packages)
            {
                if (package is null) { errors.Add("CreditPurchases:Packages contains a missing offer."); continue; }
                if (!ids.Add(package.Id)) { errors.Add("CreditPurchases:Packages must use unique IDs."); }
                try
                {
                    CreditPackage offer = CreditPackage.Create(package.Id, package.Name, package.Credits, package.AmountMinor, package.Currency);
                    if (offer.Currency != "USD") { errors.Add("CreditPurchases:Packages currently supports USD only."); }
                }
                catch (DomainException)
                {
                    errors.Add("CreditPurchases:Packages requires valid IDs, names, positive credits/prices and currency codes.");
                }
            }
        }
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    internal static bool IsMockHost(IHostEnvironment? environment) =>
        environment is not null && (environment.IsDevelopment() || environment.IsEnvironment("Testing"));

    public static bool IsMockAllowed(IHostEnvironment? environment, CreditPurchaseSettings settings) =>
        IsMockHost(environment) || settings.AllowMockInProduction;
}
