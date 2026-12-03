using BandUp.Domain.Common;

namespace BandUp.Domain.Identity;

/// <summary>Immutable signup details bound to one ticket. No account exists until consumption.</summary>
public sealed class PendingRegistration : Entity
{
    private PendingRegistration() { }
    public Guid VerificationId { get; private set; }
    public string Email { get; private set; } = null!;
    public string DisplayName { get; private set; } = null!;
    public string? PasswordHash { get; private set; }
    public Guid CodeVersion { get; private set; }
    public string? CodeMac { get; private set; }
    public int FailedAttempts { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset CodeIssuedAt { get; private set; }
    public DateTimeOffset CodeExpiresAt { get; private set; }
    public DateTimeOffset? ConsumedAt { get; private set; }
    public DateTimeOffset? InvalidatedAt { get; private set; }
    public Guid? UserId { get; private set; }
    public const int MaxFailedAttempts = 5;

    public static PendingRegistration Create(Guid verificationId, string email, string displayName, string passwordHash,
        Guid codeVersion, string codeMac, DateTimeOffset now, DateTimeOffset expiresAt, DateTimeOffset codeExpiresAt)
    {
        RequireUtc(now); RequireUtc(expiresAt); RequireUtc(codeExpiresAt);
        if (verificationId == Guid.Empty || string.IsNullOrWhiteSpace(email) || email.Length > 320 ||
            email != email.Trim() || email.IndexOf('@') <= 0 || email.EndsWith('@') ||
            string.IsNullOrWhiteSpace(displayName) || displayName.Length > 60 ||
            string.IsNullOrWhiteSpace(passwordHash) || passwordHash.Length > 200 ||
            expiresAt <= now || codeExpiresAt <= now || codeExpiresAt > expiresAt)
        { throw new DomainException("Invalid pending registration."); }
        RequireCode(codeVersion, codeMac);
        return new PendingRegistration
        {
            VerificationId = verificationId,
            Email = email,
            DisplayName = displayName,
            PasswordHash = passwordHash,
            CodeVersion = codeVersion,
            CodeMac = codeMac,
            CreatedAt = now,
            UpdatedAt = now,
            ExpiresAt = expiresAt,
            CodeIssuedAt = now,
            CodeExpiresAt = codeExpiresAt,
        };
    }

    public bool CanResend(DateTimeOffset now) => IsOpen(now) && now >= CodeIssuedAt.AddMinutes(1);
    public bool IsUsable(DateTimeOffset now) => IsOpen(now) && now < CodeExpiresAt;
    public bool IsOpen(DateTimeOffset now) => now >= UpdatedAt && now < ExpiresAt &&
        ConsumedAt is null && InvalidatedAt is null && FailedAttempts < MaxFailedAttempts;

    public void RotateCode(Guid version, string mac, DateTimeOffset now, DateTimeOffset codeExpiresAt)
    {
        RequireUtc(now); RequireUtc(codeExpiresAt); RequireCode(version, mac);
        if (!CanResend(now) || version == CodeVersion || codeExpiresAt <= now || codeExpiresAt > ExpiresAt)
        { throw new DomainException("The registration cannot issue another code yet."); }
        CodeVersion = version; CodeMac = mac; CodeIssuedAt = now; CodeExpiresAt = codeExpiresAt; UpdatedAt = now;
        // Guess counters survive resend so changing a code cannot reset the attempt budget.
    }

    public void RecordFailedAttempt(DateTimeOffset now)
    {
        RequireUtc(now);
        if (!IsUsable(now)) { throw new DomainException("The registration code is not usable."); }
        FailedAttempts++; UpdatedAt = now;
    }

    public void Consume(Guid userId, DateTimeOffset now)
    {
        RequireUtc(now);
        if (userId == Guid.Empty || !IsUsable(now)) { throw new DomainException("The registration cannot be consumed."); }
        UserId = userId; ConsumedAt = now; UpdatedAt = now; PasswordHash = null; CodeMac = null;
    }

    private static void RequireCode(Guid version, string mac)
    {
        if (version == Guid.Empty || mac is not { Length: 64 } ||
            !mac.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
        { throw new DomainException("A registration requires a version-bound code MAC."); }
    }

    private static void RequireUtc(DateTimeOffset value)
    {
        if (value.Offset != TimeSpan.Zero) { throw new DomainException("Registration timestamps must be UTC."); }
    }
}
