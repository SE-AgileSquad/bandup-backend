using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Billing;
using BandUp.Application.Features.Identity.Login;
using BandUp.Domain.Identity;
using FluentValidation;

namespace BandUp.Application.Features.Identity.Registration;

public sealed record VerifyRegistrationCommand(Guid VerificationId, string Code, string? ClientIp, string? UserAgent)
    : ICommand<VerifyRegistrationOutcome>;

public abstract record VerifyRegistrationOutcome
{
    public sealed record Completed(LoginResult Login, int CreditBalance) : VerifyRegistrationOutcome;
    public sealed record Rejected : VerifyRegistrationOutcome;
}

public sealed class VerifyRegistrationValidator : AbstractValidator<VerifyRegistrationCommand>
{
    public VerifyRegistrationValidator()
    {
        RuleFor(x => x.VerificationId).NotEmpty().OverridePropertyName("verificationId");
        RuleFor(x => x.Code).Must(code => code is { Length: 6 } && code.All(char.IsAsciiDigit))
            .WithMessage("Enter a six-digit code.").OverridePropertyName("code");
    }
}

public sealed class VerifyRegistrationHandler(IRegistrationStore registrations, IRegistrationCodeProtector codes,
    IRegistrationRateLimiter limits, IUserRepository users, ICreditService credits,
    ISessionTokenIssuer sessions, IRefreshTokenStore refreshTokens, TimeProvider clock)
    : ICommandHandler<VerifyRegistrationCommand, VerifyRegistrationOutcome>
{
    public async Task<Result<VerifyRegistrationOutcome>> HandleAsync(VerifyRegistrationCommand command, CancellationToken cancellationToken)
    {
        var pending = await registrations.FindForUpdateAsync(command.VerificationId, cancellationToken);
        var decision = await limits.AcquireVerificationAsync(pending?.Email ?? command.VerificationId.ToString("N"), command.ClientIp, cancellationToken);
        if (decision == RegistrationRateLimitDecision.ClientRateLimited)
        { return Result<VerifyRegistrationOutcome>.Failure(RegistrationErrors.RateLimited()); }
        bool matches = codes.Verify(command.VerificationId, pending?.CodeVersion ?? Guid.NewGuid(), command.Code, pending?.CodeMac);
        DateTimeOffset now = RegistrationPolicy.Now(clock);
        if (decision != RegistrationRateLimitDecision.Allowed || pending is null || !pending.IsUsable(now)) { return Rejected(); }
        if (!matches) { pending.RecordFailedAttempt(now); return Rejected(); }
        if (await users.EmailExistsAsync(pending.Email, cancellationToken)) { return Rejected(); }
        now = RegistrationPolicy.Now(clock);
        if (!pending.IsUsable(now)) { return Rejected(); }
        User user = User.Create(pending.Email, pending.DisplayName, pending.PasswordHash!, now);
        user.VerifyEmail(now);
        var issued = sessions.Issue(user, now, command.UserAgent);
        now = RegistrationPolicy.Now(clock);
        if (!pending.IsUsable(now)) { return Rejected(); }
        user.RecordLogin(now);
        await users.AddAsync(user, cancellationToken);
        Result account = await credits.OpenSignupAccountAsync(user.Id, cancellationToken);
        if (account.IsFailure) { return Result<VerifyRegistrationOutcome>.Failure(account.Error!); }
        pending.Consume(user.Id, now);
        await registrations.InvalidateOthersAsync(pending.Email, pending.Id, now, cancellationToken);
        await refreshTokens.AddAsync(issued.RefreshToken, cancellationToken);
        // Side effects are staged now. Expiry during awaited work must roll them back,
        // rather than returning the successful rejection used for incorrect guesses.
        if (RegistrationPolicy.Now(clock) >= pending.CodeExpiresAt)
        { return Result<VerifyRegistrationOutcome>.Failure(RegistrationErrors.InvalidCode()); }
        return Result<VerifyRegistrationOutcome>.Success(new VerifyRegistrationOutcome.Completed(
            new LoginResult(user.Id, user.Email, user.DisplayName, user.Role.ToString(), issued.AccessToken,
                issued.RawRefreshToken, issued.RefreshToken.ExpiresAt), CreditService.SignupBonus));
    }
    // Rejected guesses commit their attempt counters before the API returns the public 422.
    private static Result<VerifyRegistrationOutcome> Rejected() => Result<VerifyRegistrationOutcome>.Success(new VerifyRegistrationOutcome.Rejected());
}
