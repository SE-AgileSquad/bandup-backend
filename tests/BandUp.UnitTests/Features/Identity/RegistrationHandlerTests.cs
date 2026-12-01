using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Identity.Registration;
using BandUp.Domain.Identity;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace BandUp.UnitTests.Features.Identity;

public sealed class RegistrationHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 1, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly IRegistrationStore _store = Substitute.For<IRegistrationStore>();
    private readonly IRegistrationCodeProtector _codes = Substitute.For<IRegistrationCodeProtector>();
    private readonly IRegistrationRateLimiter _limits = Substitute.For<IRegistrationRateLimiter>();
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly ICreditService _credits = Substitute.For<ICreditService>();
    private readonly ISessionTokenIssuer _sessions = Substitute.For<ISessionTokenIssuer>();
    private readonly IRefreshTokenStore _refresh = Substitute.For<IRefreshTokenStore>();

    [Theory]
    [InlineData("lookup")]
    [InlineData("issuer")]
    [InlineData("credits")]
    [InlineData("refresh")]
    public async Task AUTH_17_Expiry_During_Awaited_Work_Cannot_Create_A_Completed_Registration(string stage)
    {
        var pending = Setup();
        _users.EmailExistsAsync(pending.Email, Arg.Any<CancellationToken>()).Returns(_ =>
        { if (stage == "lookup") { _clock.Advance(TimeSpan.FromMinutes(10)); } return false; });
        _sessions.Issue(Arg.Any<User>(), Arg.Any<DateTimeOffset>(), Arg.Any<string?>()).Returns(call =>
        {
            if (stage == "issuer") { _clock.Advance(TimeSpan.FromMinutes(10)); }
            return Session(call.Arg<User>());
        });
        _credits.OpenSignupAccountAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(_ =>
        { if (stage == "credits") { _clock.Advance(TimeSpan.FromMinutes(10)); } return Result.Success(); });
        _refresh.AddAsync(Arg.Any<RefreshToken>(), Arg.Any<CancellationToken>()).Returns(_ =>
        { if (stage == "refresh") { _clock.Advance(TimeSpan.FromMinutes(10)); } return Task.CompletedTask; });
        var result = await Handler().HandleAsync(new(pending.VerificationId, "012345", null, null), default);
        if (stage is "lookup" or "issuer")
        {
            result.Value.ShouldBeOfType<VerifyRegistrationOutcome.Rejected>();
            _users.ReceivedCalls().ShouldNotContain(call => call.GetMethodInfo().Name == "AddAsync");
        }
        else
        {
            result.IsFailure.ShouldBeTrue(); // The command transaction must roll back staged rows.
            result.Error!.Code.ShouldBe("INVALID_REGISTRATION_CODE");
        }
    }

    [Fact]
    public async Task AUTH_17_Credit_Failure_Is_Returned_For_Rollback_Without_A_Session()
    {
        var pending = Setup();
        _credits.OpenSignupAccountAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Result.Failure(Error.Conflict("cannot open account")));
        var result = await Handler().HandleAsync(new(pending.VerificationId, "012345", null, null), default);
        result.IsFailure.ShouldBeTrue();
        pending.ConsumedAt.ShouldBeNull();
        _refresh.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task AUTH_17_Existing_User_Is_Never_Overwritten_By_A_Pending_Signup()
    {
        var pending = Setup();
        _users.EmailExistsAsync(pending.Email, Arg.Any<CancellationToken>()).Returns(true);
        var result = await Handler().HandleAsync(new(pending.VerificationId, "012345", null, null), default);
        result.Value.ShouldBeOfType<VerifyRegistrationOutcome.Rejected>();
        _credits.ReceivedCalls().ShouldBeEmpty(); _sessions.ReceivedCalls().ShouldBeEmpty();
    }

    private PendingRegistration Setup()
    {
        var pending = PendingRegistration.Create(Guid.NewGuid(), "signup@example.test", "Signup", "hash",
            Guid.NewGuid(), new string('a', 64), Now, Now.AddMinutes(30), Now.AddMinutes(10));
        _store.FindForUpdateAsync(pending.VerificationId, Arg.Any<CancellationToken>()).Returns(pending);
        _codes.Verify(pending.VerificationId, pending.CodeVersion, "012345", pending.CodeMac).Returns(true);
        _sessions.Issue(Arg.Any<User>(), Arg.Any<DateTimeOffset>(), Arg.Any<string?>()).Returns(call => Session(call.Arg<User>()));
        _credits.OpenSignupAccountAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        return pending;
    }
    private static IssuedSession Session(User user) => new(new("access", Guid.NewGuid(), Now.AddMinutes(15)), "refresh",
        RefreshToken.Issue(user.Id, new string('b', 64), Now, Now.AddDays(7), null));
    private VerifyRegistrationHandler Handler() => new(_store, _codes, _limits, _users, _credits, _sessions, _refresh, _clock);
}
