using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using FluentValidation;

namespace BandUp.Application.Features.Identity.Profile;

public sealed record ChangePasswordCommand(string CurrentPassword, string NewPassword) : ICommand<bool>;

public sealed class ChangePasswordValidator : AbstractValidator<ChangePasswordCommand>
{
    public ChangePasswordValidator()
    {
        RuleFor(command => command.CurrentPassword).NotEmpty().MaximumLength(PasswordPolicy.MaximumLength)
            .OverridePropertyName("currentPassword");
        PasswordPolicy.Apply(RuleFor(command => command.NewPassword)).OverridePropertyName("newPassword");
        RuleFor(command => command.NewPassword).NotEqual(command => command.CurrentPassword)
            .WithMessage("Choose a password different from your current password.").OverridePropertyName("newPassword");
    }
}

public sealed class ChangePasswordHandler(
    ICurrentUser currentUser, IUserRepository users, IPasswordHasher hasher,
    IRefreshTokenStore refreshTokens, IPasswordResetTokenStore resetTokens,
    IPasswordResetChallengeStore resetChallenges, IOtpLoginChallengeStore otpChallenges,
    IAccessTokenRevocationStore accessRevocations, IPostCommitEmailQueue emailQueue, TimeProvider clock)
    : ICommandHandler<ChangePasswordCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(ChangePasswordCommand command, CancellationToken ct)
    {
        var identity = currentUser.AccessToken;
        if (!currentUser.IsAuthenticated || currentUser.UserId is not { } id || identity is null
            || identity.UserId != id || identity.TokenId == Guid.Empty)
        {
            return Result<bool>.Failure(Error.Unauthorized("Sign in to change your password."));
        }
        var user = await users.FindForUpdateAsync(id, ct);
        if (user is null || !user.IsActive)
        {
            return Result<bool>.Failure(Error.Unauthorized("Sign in to change your password."));
        }
        if (!hasher.Verify(command.CurrentPassword, user.PasswordHash))
        {
            return Result<bool>.Failure(Error.Validation(new Dictionary<string, string[]>
            { ["currentPassword"] = ["The current password is incorrect."] }));
        }
        // BCrypt can treat different long strings as the same credential. Require an effective
        // password change as well as the validator's literal inequality.
        if (hasher.Verify(command.NewPassword, user.PasswordHash))
        {
            return Result<bool>.Failure(Error.Validation(new Dictionary<string, string[]>
            { ["newPassword"] = ["Choose a password different from your current password."] }));
        }
        string hash = hasher.Hash(command.NewPassword);
        ct.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow();
        // Same user-row lock serializes password changes with reset/session mutations.
        await refreshTokens.RevokeAllForUserAsync(id, now, ct);
        await resetTokens.InvalidateAllForUserAsync(id, now, ct);
        await resetChallenges.InvalidateAllForUserAsync(id, now, ct);
        await otpChallenges.InvalidateAllForUserAsync(id, now, ct);
        user.ChangePassword(hash);
        // Same Redis/SQL failure semantics as logout: a failed revocation aborts the command;
        // a later SQL failure may still leave the current JWT blacklisted.
        await accessRevocations.RevokeAsync(identity.TokenId, identity.ExpiresAt, ct);
        emailQueue.Enqueue(new EmailMessage(user.Email, "Your BandUp password has changed",
            "Your BandUp password has been changed.\n\nIf you did not make this change, contact support."));
        return Result<bool>.Success(true);
    }
}
