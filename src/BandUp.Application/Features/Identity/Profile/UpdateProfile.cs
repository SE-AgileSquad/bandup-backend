using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using FluentValidation;

namespace BandUp.Application.Features.Identity.Profile;

public sealed record UpdateProfileCommand(string FullName) : ICommand<bool>;

public sealed class UpdateProfileValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileValidator()
    {
        RuleFor(command => command.FullName).NotEmpty()
            .Must(name => name is null || name.Trim().Length <= 60)
            .WithMessage("The full name must not exceed 60 characters.")
            .OverridePropertyName("fullName");
    }
}

public sealed class UpdateProfileHandler(ICurrentUser currentUser, IUserRepository users)
    : ICommandHandler<UpdateProfileCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(UpdateProfileCommand command, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } id)
        {
            return Result<bool>.Failure(Error.Unauthorized("Sign in to access your profile."));
        }
        var user = await users.FindForUpdateAsync(id, ct);
        if (user is null || !user.IsActive)
        {
            return Result<bool>.Failure(Error.Unauthorized("Sign in to access your profile."));
        }
        user.ChangeDisplayName(command.FullName);
        return Result<bool>.Success(true);
    }
}
