using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using FluentValidation;

namespace BandUp.Application.Features.Identity.Registration;

public sealed record ResendRegistrationCommand(Guid VerificationId, string? CaptchaToken, string? ClientIp)
    : ICommand<RegistrationChallengeDto>;

public sealed class ResendRegistrationValidator : AbstractValidator<ResendRegistrationCommand>
{
    public ResendRegistrationValidator()
    {
        RuleFor(x => x.VerificationId).NotEmpty().OverridePropertyName("verificationId");
        RuleFor(x => x.CaptchaToken).NotEmpty().MaximumLength(2048).OverridePropertyName("captchaToken");
    }
}

public sealed class ResendRegistrationHandler(IRegistrationStore registrations, IRegistrationCodeProtector codes,
    IRegistrationRateLimiter limits, ICaptchaVerifier captcha, IPostCommitEmailQueue emails, TimeProvider clock)
    : ICommandHandler<ResendRegistrationCommand, RegistrationChallengeDto>
{
    public async Task<Result<RegistrationChallengeDto>> HandleAsync(ResendRegistrationCommand command, CancellationToken cancellationToken)
    {
        var checkedCaptcha = await captcha.VerifyAsync(command.CaptchaToken, command.ClientIp, cancellationToken);
        if (checkedCaptcha != CaptchaOutcome.Valid)
        { return Result<RegistrationChallengeDto>.Failure(checkedCaptcha == CaptchaOutcome.InvalidToken ? Error.CaptchaFailed() : Error.CaptchaUnavailable()); }
        var pending = await registrations.FindForUpdateAsync(command.VerificationId, cancellationToken);
        var decision = await limits.AcquireRequestAsync(pending?.Email ?? command.VerificationId.ToString("N"), command.ClientIp, cancellationToken);
        if (decision != RegistrationRateLimitDecision.Allowed)
        { return Result<RegistrationChallengeDto>.Failure(RegistrationErrors.RateLimited()); }
        DateTimeOffset now = RegistrationPolicy.Now(clock);
        if (pending is null || !pending.IsOpen(now))
        { return Result<RegistrationChallengeDto>.Failure(RegistrationErrors.InvalidCode()); }
        if (!pending.CanResend(now)) { return Result<RegistrationChallengeDto>.Failure(RegistrationErrors.RateLimited()); }
        string code = codes.GenerateCode();
        for (int retry = 0; codes.Verify(pending.VerificationId, pending.CodeVersion, code, pending.CodeMac); retry++)
        {
            if (retry >= 4) { throw new InvalidOperationException("The registration code generator could not rotate the code."); }
            code = codes.GenerateCode();
        }
        Guid version = Guid.NewGuid();
        DateTimeOffset expiry = now.Add(RegistrationPolicy.CodeLifetime);
        if (expiry > pending.ExpiresAt) { expiry = pending.ExpiresAt; }
        pending.RotateCode(version, codes.Protect(pending.VerificationId, version, code), now, expiry);
        RegistrationEmail.Enqueue(emails, pending, code);
        return Result<RegistrationChallengeDto>.Success(RegistrationPolicy.Describe(pending));
    }
}
