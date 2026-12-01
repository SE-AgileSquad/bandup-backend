namespace BandUp.Application.Features.Identity.Registration;

public enum RegistrationRateLimitDecision
{
    Allowed,
    AccountSuppressed,
    ClientRateLimited,
}
