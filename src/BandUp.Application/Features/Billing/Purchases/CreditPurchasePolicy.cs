namespace BandUp.Application.Features.Billing.Purchases;

/// <summary>Validated runtime policy. The Infrastructure options adapter supplies the configured duration.</summary>
public sealed class CreditPurchasePolicy
{
    public const int DefaultOrderLifetimeMinutes = 15;
    public const int MinimumOrderLifetimeMinutes = 1;
    public const int MaximumOrderLifetimeMinutes = 60;

    public CreditPurchasePolicy(int orderLifetimeMinutes)
    {
        if (orderLifetimeMinutes is < MinimumOrderLifetimeMinutes or > MaximumOrderLifetimeMinutes)
        {
            throw new ArgumentOutOfRangeException(nameof(orderLifetimeMinutes),
                "The purchase lifetime must be between 1 and 60 minutes.");
        }
        OrderLifetime = TimeSpan.FromMinutes(orderLifetimeMinutes);
    }

    public TimeSpan OrderLifetime { get; }

    public DateTimeOffset ExpiresAt(DateTimeOffset now)
    {
        if (now.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException("The purchase clock must be UTC.", nameof(now));
        }
        return now.Add(OrderLifetime);
    }
}
