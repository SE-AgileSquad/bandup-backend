using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity;

namespace BandUp.Application.Features.Billing.Purchases;

public sealed class PurchaseUserAccess(ICurrentUser currentUser, IUserRepository users)
{
    public async Task<Result<Guid>> RequireAsync(CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } userId || userId == Guid.Empty)
        {
            return Result<Guid>.Failure(Error.Unauthorized("Sign in to access this resource."));
        }

        return await users.IsActiveAsync(userId, cancellationToken)
            ? Result<Guid>.Success(userId)
            : Result<Guid>.Failure(Error.Forbidden("An active user account is required."));
    }
}
