using BandUp.Application.Features.Billing.Purchases;

namespace BandUp.Infrastructure.Configuration;

public sealed class CreditPurchaseSettings
{
    public const string SectionName = "CreditPurchases";
    public const string MockProvider = "Mock";
    public bool Enabled { get; set; }
    public bool AllowMockInProduction { get; set; }
    public string Provider { get; set; } = MockProvider;
    public int OrderLifetimeMinutes { get; set; } = CreditPurchasePolicy.DefaultOrderLifetimeMinutes;
    public List<CreditPackageSettings> Packages { get; set; } = [];
}

public sealed class CreditPackageSettings
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Credits { get; set; }
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = "USD";
    public bool Enabled { get; set; } = true;
}
