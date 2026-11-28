namespace BandUp.Application.Features.Billing.Purchases;

internal static class PurchaseClock
{
    internal static DateTimeOffset Read(TimeProvider provider)
    {
        DateTimeOffset now = provider.GetUtcNow();
        // Match PostgreSQL microseconds so the initial response and a persisted replay agree.
        return now.AddTicks(-(now.Ticks % 10));
    }
}
