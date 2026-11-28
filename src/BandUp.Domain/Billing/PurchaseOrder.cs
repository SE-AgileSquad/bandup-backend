using BandUp.Domain.Common;

namespace BandUp.Domain.Billing;

/// <summary>
/// A one-time purchase with separate payment and fulfillment state. Call payment transitions
/// only with server-verified provider information; a browser redirect is not payment evidence.
/// </summary>
public sealed class PurchaseOrder : Entity
{
    public const int MaxProviderLength = 32;
    public const int MaxPaymentReferenceLength = 200;

    private PurchaseOrder() { }

    public Guid UserId { get; private set; }
    public Guid RequestId { get; private set; }
    public Guid PackageId { get; private set; }
    public string PackageName { get; private set; } = null!;
    public int Credits { get; private set; }
    public long AmountMinor { get; private set; }
    public string Currency { get; private set; } = null!;
    public string Provider { get; private set; } = null!;
    public string? PaymentReference { get; private set; }
    public PurchasePaymentStatus PaymentStatus { get; private set; } = PurchasePaymentStatus.Pending;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? PaymentResolvedAt { get; private set; }
    public DateTimeOffset? FulfilledAt { get; private set; }
    public Guid? CreditLedgerEntryId { get; private set; }
    public bool IsFulfilled => FulfilledAt.HasValue;

    public static PurchaseOrder Create(
        Guid userId, Guid requestId, CreditPackage package, string provider,
        DateTimeOffset now, DateTimeOffset expiresAt)
    {
        ArgumentNullException.ThrowIfNull(package);
        RequireUtc(now);
        RequireUtc(expiresAt);
        if (userId == Guid.Empty || requestId == Guid.Empty || expiresAt <= now ||
            string.IsNullOrWhiteSpace(provider) || provider.Length > MaxProviderLength ||
            !provider.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            throw new DomainException("A purchase requires an owner, request ID, provider and future expiry.");
        }

        return new PurchaseOrder
        {
            UserId = userId,
            RequestId = requestId,
            PackageId = package.Id,
            PackageName = package.Name,
            Credits = package.Credits,
            AmountMinor = package.AmountMinor,
            Currency = package.Currency,
            Provider = provider,
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = expiresAt,
        };
    }

    public PurchasePaymentStatus EffectivePaymentStatus(DateTimeOffset now)
    {
        RequireUtc(now);
        return PaymentStatus == PurchasePaymentStatus.Pending && now >= ExpiresAt
            ? PurchasePaymentStatus.Expired
            : PaymentStatus;
    }

    public bool AttachPayment(string paymentReference, DateTimeOffset now)
    {
        RequireCurrentTime(now);
        RequirePending(now);
        if (string.IsNullOrWhiteSpace(paymentReference) || paymentReference.Length > MaxPaymentReferenceLength ||
            paymentReference.Any(char.IsControl) || paymentReference != paymentReference.Trim())
        {
            throw new DomainException("A payment reference must be non-empty and within its length limit.");
        }

        if (PaymentReference is not null)
        {
            if (PaymentReference != paymentReference)
            {
                throw new DomainException("A purchase cannot be rebound to another payment.");
            }
            return false;
        }

        PaymentReference = paymentReference;
        UpdatedAt = now;
        return true;
    }

    /// <summary>Repeated identical terminal outcomes are harmless; contradictory outcomes are rejected.</summary>
    public bool RecordPaymentOutcome(
        string provider, string paymentReference, long amountMinor, string currency,
        PurchasePaymentStatus status, DateTimeOffset now)
    {
        RequireCurrentTime(now);
        if (status is not (PurchasePaymentStatus.Succeeded or PurchasePaymentStatus.Failed or PurchasePaymentStatus.Cancelled))
        {
            throw new DomainException("Only success, failure or cancellation can be recorded as a payment outcome.");
        }

        if (Provider != provider || PaymentReference is null || PaymentReference != paymentReference ||
            AmountMinor != amountMinor || Currency != currency)
        {
            throw new DomainException("The verified payment must match the order provider, reference, amount and currency.");
        }

        if (PaymentStatus == status)
        {
            return false;
        }

        RequirePending(now);
        PaymentStatus = status;
        PaymentResolvedAt = now;
        UpdatedAt = now;
        return true;
    }

    public bool Expire(DateTimeOffset now)
    {
        RequireCurrentTime(now);
        if (PaymentStatus != PurchasePaymentStatus.Pending || now < ExpiresAt)
        {
            return false;
        }

        PaymentStatus = PurchasePaymentStatus.Expired;
        PaymentResolvedAt = now;
        UpdatedAt = now;
        return true;
    }

    /// <summary>The application must save this transition, the balance and the ledger in one transaction.</summary>
    public bool MarkFulfilled(CreditLedgerEntry entry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RequireCurrentTime(now);
        if (PaymentStatus != PurchasePaymentStatus.Succeeded ||
            entry.UserId != UserId || entry.Delta != Credits ||
            entry.Reason != CreditLedgerEntry.PurchaseGrantReason || entry.ReferenceId != Id ||
            entry.CreatedAt.Offset != TimeSpan.Zero || entry.CreatedAt < PaymentResolvedAt || entry.CreatedAt > now)
        {
            throw new DomainException("Fulfillment requires a matching purchase grant for a successful payment.");
        }

        if (IsFulfilled)
        {
            if (CreditLedgerEntryId != entry.Id)
            {
                throw new DomainException("A purchase can have only one fulfillment ledger entry.");
            }
            return false;
        }

        CreditLedgerEntryId = entry.Id;
        FulfilledAt = now;
        UpdatedAt = now;
        return true;
    }

    private void RequirePending(DateTimeOffset now)
    {
        if (PaymentStatus != PurchasePaymentStatus.Pending || now >= ExpiresAt)
        {
            throw new DomainException("The purchase is closed or its payment deadline has passed.");
        }
    }

    private void RequireCurrentTime(DateTimeOffset now)
    {
        RequireUtc(now);
        if (now < UpdatedAt)
        {
            throw new DomainException("A purchase transition cannot precede its last update.");
        }
    }

    private static void RequireUtc(DateTimeOffset value)
    {
        if (value.Offset != TimeSpan.Zero)
        {
            throw new DomainException("Purchase timestamps must be UTC.");
        }
    }
}
