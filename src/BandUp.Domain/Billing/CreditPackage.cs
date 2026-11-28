using BandUp.Domain.Common;

namespace BandUp.Domain.Billing;

/// <summary>An immutable offer. Orders copy its values instead of reading a mutable catalog later.</summary>
public sealed class CreditPackage : ValueObject
{
    public const int MaxNameLength = 100;

    private CreditPackage(Guid id, string name, int credits, long amountMinor, string currency)
    {
        Id = id;
        Name = name;
        Credits = credits;
        AmountMinor = amountMinor;
        Currency = currency;
    }

    public Guid Id { get; }
    public string Name { get; }
    public int Credits { get; }
    public long AmountMinor { get; }
    public string Currency { get; }

    public static CreditPackage Create(Guid id, string name, int credits, long amountMinor, string currency)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxNameLength ||
            name.Any(char.IsControl) || credits <= 0 || amountMinor <= 0)
        {
            throw new DomainException("A credit package requires an ID, name, positive credit quantity and positive price.");
        }

        string normalizedCurrency = currency?.Trim().ToUpperInvariant() ?? string.Empty;
        if (normalizedCurrency.Length != 3 || !normalizedCurrency.All(char.IsAsciiLetterUpper))
        {
            throw new DomainException("A credit package currency must contain three ASCII letters.");
        }

        return new CreditPackage(id, name.Trim(), credits, amountMinor, normalizedCurrency);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Id;
        yield return Name;
        yield return Credits;
        yield return AmountMinor;
        yield return Currency;
    }
}
