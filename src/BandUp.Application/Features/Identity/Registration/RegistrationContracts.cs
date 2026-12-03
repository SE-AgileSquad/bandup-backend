using BandUp.Application.Common;
using BandUp.Domain.Identity;

namespace BandUp.Application.Features.Identity.Registration;

public sealed record RegistrationChallengeDto(Guid VerificationId, string MaskedEmail, int CodeLength,
    DateTimeOffset ExpiresAt, DateTimeOffset ResendAvailableAt);

public static class RegistrationPolicy
{
    public const string ProtectionPurpose = "bandup:registration:v1";
    public const int CodeLength = 6;
    public const int MaxRequestsPerEmail = 5;
    public const int MaxRequestsPerIp = 20;
    public const int MaxVerificationAttemptsPerEmail = 20;
    public const int MaxVerificationAttemptsPerIp = 100;
    public static TimeSpan CodeLifetime { get; } = TimeSpan.FromMinutes(10);
    public static TimeSpan RegistrationLifetime { get; } = TimeSpan.FromMinutes(30);
    public static TimeSpan ResendCooldown { get; } = TimeSpan.FromMinutes(1);
    public static TimeSpan RequestWindow { get; } = TimeSpan.FromHours(1);
    public static TimeSpan VerificationWindow { get; } = TimeSpan.FromMinutes(15);
    public static DateTimeOffset Now(TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        return now.AddTicks(-(now.Ticks % 10));
    }
    public static RegistrationChallengeDto Describe(PendingRegistration registration)
    {
        int at = registration.Email.IndexOf('@');
        return new(registration.VerificationId, registration.Email[..1] + "***" + registration.Email[at..], CodeLength,
            registration.CodeExpiresAt, registration.CodeIssuedAt.Add(ResendCooldown));
    }
}

public static class RegistrationErrors
{
    public static Error InvalidCode() => new("INVALID_REGISTRATION_CODE", "The registration code is invalid or has expired.", ErrorType.Unprocessable);
    public static Error RateLimited() => new("REGISTRATION_RATE_LIMITED", "Too many registration attempts. Try again later.", ErrorType.TooManyRequests);
}
