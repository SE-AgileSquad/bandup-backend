using BandUp.Domain.Identity;

namespace BandUp.Application.Features.Identity.Registration;

public interface IRegistrationStore
{
    Task LockEmailAsync(string email, CancellationToken cancellationToken);
    Task AddAsync(PendingRegistration registration, CancellationToken cancellationToken);
    Task<PendingRegistration?> FindForUpdateAsync(Guid verificationId, CancellationToken cancellationToken);
    Task InvalidateOthersAsync(string email, Guid retainedId, DateTimeOffset now, CancellationToken cancellationToken);
}
