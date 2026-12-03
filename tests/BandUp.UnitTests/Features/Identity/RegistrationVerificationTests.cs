using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Identity.Register;
using BandUp.Application.Features.Identity.Registration;
using BandUp.Domain.Common;
using BandUp.Domain.Identity;
using BandUp.Infrastructure.Configuration;
using BandUp.Infrastructure.Security;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace BandUp.UnitTests.Features.Identity;

public sealed class RegistrationVerificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 1, 0, 0, TimeSpan.Zero);
    private static readonly Guid Ticket = Guid.NewGuid();
    private static readonly Guid Version = Guid.NewGuid();
    private static readonly IOptions<OtpLoginSettings> Options = Microsoft.Extensions.Options.Options.Create(new OtpLoginSettings
    { CodeProtectionKey = Convert.ToBase64String(Enumerable.Repeat((byte)44, 32).ToArray()) });

    [Fact]
    public void AUTH_17_Registration_Stores_Immutable_Details_And_Consumes_Only_Once()
    {
        var pending = Pending();
        pending.Email.ShouldBe("register@example.test");
        pending.IsUsable(Now).ShouldBeTrue();
        var user = User.Create(pending.Email, pending.DisplayName, pending.PasswordHash!, Now);
        user.VerifyEmail(Now);
        pending.Consume(user.Id, Now);
        pending.UserId.ShouldBe(user.Id);
        pending.PasswordHash.ShouldBeNull(); pending.CodeMac.ShouldBeNull();
        user.EmailVerifiedAt.ShouldBe(Now);
        pending.IsUsable(Now).ShouldBeFalse();
        Should.Throw<DomainException>(() => pending.Consume(Guid.NewGuid(), Now));
    }

    [Fact]
    public void AUTH_17_Expiry_Exhaustion_And_Resend_Preserve_The_Total_Guess_Budget()
    {
        var pending = Pending();
        pending.CanResend(Now.AddSeconds(59)).ShouldBeFalse();
        pending.RecordFailedAttempt(Now);
        pending.RotateCode(Guid.NewGuid(), new string('b', 64), Now.AddMinutes(1), Now.AddMinutes(11));
        pending.FailedAttempts.ShouldBe(1);
        pending.IsUsable(Now.AddMinutes(11)).ShouldBeFalse();
        for (int attempt = 0; attempt < 4; attempt++) { pending.RecordFailedAttempt(Now.AddMinutes(2)); }
        pending.IsUsable(Now.AddMinutes(2)).ShouldBeFalse();
        pending.CanResend(Now.AddMinutes(3)).ShouldBeFalse();
        Should.Throw<DomainException>(() => pending.RotateCode(Guid.NewGuid(), new string('c', 64), Now.AddMinutes(3), Now.AddMinutes(13)));
    }

    [Fact]
    public void AUTH_17_Timestamps_And_Code_Metadata_Are_Guarded()
    {
        Should.Throw<DomainException>(() => PendingRegistration.Create(Ticket, "a@example.test", "Name", "hash", Version,
            new string('a', 64), Now.ToOffset(TimeSpan.FromHours(1)), Now.AddMinutes(30), Now.AddMinutes(10)));
        Should.Throw<DomainException>(() => PendingRegistration.Create(Ticket, "a@example.test", "Name", "hash", Guid.Empty,
            new string('a', 64), Now, Now.AddMinutes(30), Now.AddMinutes(10)));
        Should.Throw<DomainException>(() => Pending().Consume(Guid.Empty, Now));
        var user = User.Create("a@example.test", "Name", "hash", Now);
        Should.Throw<DomainException>(() => user.VerifyEmail(Now.AddSeconds(-1)));
        user.EmailVerifiedAt.ShouldBeNull(); // Legacy/trusted accounts do not gain invented verification timestamps.
    }

    [Fact]
    public void AUTH_17_Code_Macs_Are_Separate_From_Login_And_Bound_To_Ticket_And_Version()
    {
        RegistrationCodeProtector registration = new(Options);
        OtpLoginCodeProtector login = new(Options);
        string mac = registration.Protect(Ticket, Version, "012345");
        registration.Verify(Ticket, Version, "012345", mac).ShouldBeTrue();
        registration.Verify(Guid.NewGuid(), Version, "012345", mac).ShouldBeFalse();
        registration.Verify(Ticket, Guid.NewGuid(), "012345", mac).ShouldBeFalse();
        registration.Verify(Ticket, Version, "12345", mac).ShouldBeFalse();
        login.Verify(Ticket, Version, "012345", mac).ShouldBeFalse();
        registration.Verify(Ticket, Version, "012345", login.Protect(Ticket, Version, "012345")).ShouldBeFalse();
        for (int index = 0; index < 100; index++)
        {
            string code = registration.GenerateCode();
            code.Length.ShouldBe(6); code.All(char.IsAsciiDigit).ShouldBeTrue();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    [InlineData("１２３４５６")]
    public void AUTH_17_Verify_Requires_A_Ticket_And_Six_Ascii_Digits(string? code)
    {
        new VerifyRegistrationValidator().Validate(new VerifyRegistrationCommand(Ticket, code!, null, null)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void AUTH_17_Start_And_Resend_Require_Captcha_And_Existing_Password_Policy()
    {
        new RegisterValidator().Validate(new RegisterCommand("a@example.test", "Short123", "Name", "token", null)).IsValid.ShouldBeFalse();
        new RegisterValidator().Validate(new RegisterCommand("a@example.test", "LongPassword123", "Name", null, null)).IsValid.ShouldBeFalse();
        new ResendRegistrationValidator().Validate(new ResendRegistrationCommand(Ticket, null, null)).IsValid.ShouldBeFalse();
        new VerifyRegistrationValidator().Validate(new VerifyRegistrationCommand(Guid.Empty, "012345", null, null)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public async Task AUTH_17_Quotas_Normalize_Email_Apply_Cooldown_And_Use_A_Separate_Namespace()
    {
        FakeTimeProvider clock = new(Now);
        RegistrationRateLimitKeys keys = new(Options);
        InMemoryRegistrationRateLimiter limiter = new(keys, clock);
        (await limiter.AcquireRequestAsync("a@example.test", "127.0.0.1", default)).ShouldBe(RegistrationRateLimitDecision.Allowed);
        (await limiter.AcquireRequestAsync("A@EXAMPLE.TEST", "127.0.0.1", default)).ShouldBe(RegistrationRateLimitDecision.AccountSuppressed);
        clock.Advance(TimeSpan.FromMinutes(1));
        (await limiter.AcquireRequestAsync("A@EXAMPLE.TEST", "127.0.0.1", default)).ShouldBe(RegistrationRateLimitDecision.Allowed);
        keys.Email("a@example.test").ShouldBe(keys.Email(" A@EXAMPLE.TEST "));
        keys.Email("a@example.test").ShouldNotBe(new OtpLoginRateLimitKeys(Options).Email("a@example.test"));
        for (int index = 0; index < 100; index++)
        { await limiter.AcquireVerificationAsync("a@example.test", "192.0.2.1", default); }
        (await limiter.AcquireVerificationAsync("b@example.test", "192.0.2.1", default)).ShouldBe(RegistrationRateLimitDecision.ClientRateLimited);
    }

    private static PendingRegistration Pending() => PendingRegistration.Create(Ticket, "register@example.test", "Registrant", "hash",
        Version, new string('a', 64), Now, Now.AddMinutes(30), Now.AddMinutes(10));
}
