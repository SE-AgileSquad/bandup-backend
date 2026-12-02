using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity.Registration;
using BandUp.Domain.Identity;

namespace BandUp.Application.Features.Identity.Register;

public sealed class RegisterHandler(IUserRepository users, IPasswordHasher passwords, ICaptchaVerifier captcha,
    IRegistrationStore registrations, IRegistrationCodeProtector codes, IRegistrationRateLimiter limits,
    IPostCommitEmailQueue emails, TimeProvider clock) : ICommandHandler<RegisterCommand, RegistrationChallengeDto>
{
    public async Task<Result<RegistrationChallengeDto>> HandleAsync(RegisterCommand command, CancellationToken cancellationToken)
    {
        var captchaResult = await captcha.VerifyAsync(command.CaptchaToken, command.ClientIp, cancellationToken);
        if (captchaResult != CaptchaOutcome.Valid)
        { return Result<RegistrationChallengeDto>.Failure(captchaResult == CaptchaOutcome.InvalidToken ? Error.CaptchaFailed() : Error.CaptchaUnavailable()); }
        string email = command.Email.Trim();
        var decision = await limits.AcquireRequestAsync(email, command.ClientIp, cancellationToken);
        if (decision == RegistrationRateLimitDecision.ClientRateLimited)
        { return Result<RegistrationChallengeDto>.Failure(RegistrationErrors.RateLimited()); }
        await registrations.LockEmailAsync(email, cancellationToken);
        if (await users.EmailExistsAsync(email, cancellationToken))
        { return Result<RegistrationChallengeDto>.Failure(Error.EmailTaken()); }
        if (decision != RegistrationRateLimitDecision.Allowed)
        { return Result<RegistrationChallengeDto>.Failure(RegistrationErrors.RateLimited()); }
        string hash = passwords.Hash(command.Password);
        DateTimeOffset now = RegistrationPolicy.Now(clock);
        Guid ticket = Guid.NewGuid(), version = Guid.NewGuid();
        string code = codes.GenerateCode();
        var pending = PendingRegistration.Create(ticket, email, command.DisplayName.Trim(), hash,
            version, codes.Protect(ticket, version, code), now, now.Add(RegistrationPolicy.RegistrationLifetime), now.Add(RegistrationPolicy.CodeLifetime));
        await registrations.AddAsync(pending, cancellationToken);
        RegistrationEmail.Enqueue(emails, pending, code);
        return Result<RegistrationChallengeDto>.Success(RegistrationPolicy.Describe(pending));
    }
}
