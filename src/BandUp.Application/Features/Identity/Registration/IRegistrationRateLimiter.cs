namespace BandUp.Application.Features.Identity.Registration;

/// <summary>Atomic quotas count eligible and ineligible accounts alike, independently of database rollback.</summary>
public interface IRegistrationRateLimiter
{
    Task<RegistrationRateLimitDecision> AcquireRequestAsync(string email, string? clientIp, CancellationToken cancellationToken);

    Task<RegistrationRateLimitDecision> AcquireVerificationAsync(string email, string? clientIp, CancellationToken cancellationToken);
}
