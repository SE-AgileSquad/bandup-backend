using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Identity.Registration;
using BandUp.Domain.Billing;
using BandUp.Infrastructure.Email;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class RegistrationVerificationHttpTests(BandUpTestEnvironment environment)
{
    private const string Password = "RegistrationPass123!";
    private const string Root = "/api/auth/register";

    [Fact]
    public async Task AUTH_17_Swagger_Publishes_The_New_Routes_And_Only_The_Required_Verification_Fields()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = Client(factory);
        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        var paths = document.GetProperty("paths");
        paths.TryGetProperty(Root + "/email/send", out _).ShouldBeFalse();
        using var removedRoute = await client.PostAsJsonAsync(Root + "/email/send",
            new { email = Email(), password = Password, displayName = "Registration tester", captchaToken = "fake-captcha-token" });
        removedRoute.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreach (string path in new[] { Root, Root + "/email/verify", Root + "/email/resend" })
        {
            var responses = document.GetProperty("paths").GetProperty(path).GetProperty("post").GetProperty("responses");
            foreach (string status in new[] { "400", "415", "422", "429", "500", path.EndsWith("verify") ? "200" : "202" })
            { responses.TryGetProperty(status, out _).ShouldBeTrue(path + " " + status); }
        }
        var fields = document.GetProperty("components").GetProperty("schemas").GetProperty("VerifyRegistrationRequest").GetProperty("properties");
        fields.EnumerateObject().Select(x => x.Name).Order().ShouldBe(["code", "verificationId"]);
        fields.GetProperty("code").GetProperty("type").GetString().ShouldBe("string");
    }

    [Fact]
    public async Task AUTH_17_First_Session_Support_Does_Not_Allow_Missing_Owners_Or_Writes_Without_A_Transaction()
    {
        await using var db = Context();
        var user = BandUp.Domain.Identity.User.Create(Email(), "New owner", "hash", DateTimeOffset.UtcNow);
        db.Users.Add(user);
        var token = BandUp.Domain.Identity.RefreshToken.Issue(user.Id, new string('a', 64), user.CreatedAt, user.CreatedAt.AddDays(7), null);
        var store = new EfRefreshTokenStore(db);
        await Should.ThrowAsync<InvalidOperationException>(() => store.AddAsync(token, default));
        await using var transaction = await db.Database.BeginTransactionAsync();
        var missingOwner = BandUp.Domain.Identity.RefreshToken.Issue(Guid.NewGuid(), new string('b', 64), user.CreatedAt, user.CreatedAt.AddDays(7), null);
        await Should.ThrowAsync<InvalidOperationException>(() => store.AddAsync(missingOwner, default));
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task AUTH_17_Start_Only_Stores_Pending_Details_And_Verify_Creates_A_Complete_Session()
    {
        TestLogSink logs = new();
        await using BandUpApiFactory factory = new(environment, logSink: logs);
        using HttpClient browser = factory.CreateClient();
        browser.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        string email = Email();
        using var start = await StartAsync(browser, email);
        var challenge = await ChallengeAsync(start);
        challenge.CodeLength.ShouldBe(6);
        challenge.MaskedEmail.ShouldBe("r***@example.test");
        start.Headers.CacheControl!.NoStore.ShouldBeTrue();
        start.Headers.Contains("Set-Cookie").ShouldBeFalse();
        string rawStart = await start.Content.ReadAsStringAsync();
        rawStart.ShouldNotContain(email); rawStart.ShouldNotContain(Password);
        string code = await RegistrationTestData.CodeAsync(factory, email);
        rawStart.ShouldNotContain($"\"{code}\"");
        await using (var db = Context())
        {
            var pending = await db.PendingRegistrations.SingleAsync(x => x.VerificationId == challenge.VerificationId);
            BCrypt.Net.BCrypt.Verify(Password, pending.PasswordHash).ShouldBeTrue();
            pending.CodeMac.ShouldNotBe(code);
            pending.CodeExpiresAt.ShouldBe(challenge.ExpiresAt);
            pending.CodeExpiresAt.ShouldBe(pending.CreatedAt.AddMinutes(10));
            pending.ExpiresAt.ShouldBe(pending.CreatedAt.AddMinutes(30));
            (await db.Users.AnyAsync(x => x.Email == email)).ShouldBeFalse();
        }
        using var before = await browser.PostAsJsonAsync("/api/auth/login", new { email, password = Password, captchaToken = "fake-captcha-token" });
        before.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var otpRequest = await browser.PostAsJsonAsync("/api/auth/otp/request", new { email, captchaToken = "fake-captcha-token" });
        otpRequest.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        using var otpVerify = await browser.PostAsJsonAsync("/api/auth/otp/verify", new { email, code });
        otpVerify.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var forgot = await browser.PostAsJsonAsync("/api/auth/forgot-password", new { email });
        forgot.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        using var resetVerify = await browser.PostAsJsonAsync("/api/auth/verify-reset-code", new { email, code });
        resetVerify.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        await DrainAsync(factory);
        factory.Services.GetRequiredService<InMemoryEmailSender>().Messages.Count(x => x.Subject != "Barrier").ShouldBe(1);
        using var verify = await VerifyAsync(browser, challenge.VerificationId, code);
        verify.StatusCode.ShouldBe(HttpStatusCode.OK, await verify.Content.ReadAsStringAsync());
        var body = await verify.Content.ReadFromJsonAsync<JsonElement>();
        Guid userId = body.GetProperty("user").GetProperty("id").GetGuid();
        body.GetProperty("user").GetProperty("creditBalance").GetInt32().ShouldBe(3);
        body.GetProperty("user").GetProperty("role").GetString().ShouldBe("User");
        body.EnumerateObject().Select(x => x.Name).ShouldBe(["user"]);
        verify.Headers.GetValues("Set-Cookie").Count().ShouldBe(2);
        verify.Headers.GetValues("Set-Cookie").ShouldAllBe(x => x.Contains("httponly", StringComparison.OrdinalIgnoreCase));
        await using (var db = Context())
        {
            var pending = await db.PendingRegistrations.SingleAsync(x => x.VerificationId == challenge.VerificationId);
            pending.UserId.ShouldBe(userId); pending.ConsumedAt.ShouldNotBeNull();
            pending.PasswordHash.ShouldBeNull(); pending.CodeMac.ShouldBeNull();
            var user = await db.Users.SingleAsync(x => x.Id == userId);
            user.EmailVerifiedAt.ShouldBe(user.CreatedAt);
            (user.EmailVerifiedAt <= pending.ConsumedAt).ShouldBeTrue();
            (await db.CreditAccounts.SingleAsync(x => x.UserId == userId)).Balance.ShouldBe(3);
            var ledger = await db.CreditLedger.SingleAsync(x => x.UserId == userId);
            ledger.Reason.ShouldBe(CreditLedgerEntry.SignupBonusReason); ledger.Delta.ShouldBe(3);
            (await db.RefreshTokens.CountAsync(x => x.UserId == userId)).ShouldBe(1);
        }
        using var me = await browser.GetAsync("/api/auth/me");
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var replay = await VerifyAsync(browser, challenge.VerificationId, code);
        await RejectedAsync(replay);
        using var refresh = await browser.PostAsJsonAsync("/api/auth/refresh", new { });
        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var logout = await browser.PostAsJsonAsync("/api/auth/logout", new { });
        logout.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var passwordLogin = await browser.PostAsJsonAsync("/api/auth/login", new { email, password = Password, captchaToken = "fake-captcha-token" });
        passwordLogin.StatusCode.ShouldBe(HttpStatusCode.OK);
        await logs.WaitForAsync(x => x.RenderMessage().Contains("register/email/verify"));
        string rendered = string.Join('\n', logs.Events.Select(x => x.RenderMessage() + " " + string.Join(' ', x.Properties)));
        rendered.ShouldNotContain(email); rendered.ShouldNotContain(Password); rendered.ShouldNotContain(code);
    }

    [Fact]
    public async Task AUTH_17_Wrong_Guesses_Commit_And_Five_Guesses_Exhaust_The_Ticket()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = Client(factory);
        string email = Email();
        using var start = await StartAsync(client, email);
        var challenge = await ChallengeAsync(start);
        string code = await RegistrationTestData.CodeAsync(factory, email);
        string wrong = code == "999999" ? "888888" : "999999";
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            using var response = await VerifyAsync(client, challenge.VerificationId, wrong);
            await RejectedAsync(response);
            await using var check = Context();
            (await check.PendingRegistrations.SingleAsync(x => x.VerificationId == challenge.VerificationId)).FailedAttempts.ShouldBe(attempt);
        }
        using var correct = await VerifyAsync(client, challenge.VerificationId, code);
        await RejectedAsync(correct);
        await using var db = Context();
        (await db.Users.AnyAsync(x => x.Email == email)).ShouldBeFalse();
    }

    [Fact]
    public async Task AUTH_17_Resend_Rotates_Code_And_Preserves_Details_And_Guess_Count()
    {
        TestClock clock = new();
        await using BandUpApiFactory factory = new(environment, configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = Client(factory);
        string email = Email();
        using var start = await StartAsync(client, email);
        var challenge = await ChallengeAsync(start);
        string oldCode = await RegistrationTestData.CodeAsync(factory, email);
        using var wrong = await VerifyAsync(client, challenge.VerificationId, oldCode == "999999" ? "888888" : "999999");
        await RejectedAsync(wrong);
        using var early = await ResendAsync(client, challenge.VerificationId);
        early.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        clock.Advance(TimeSpan.FromMinutes(1));
        using var resend = await ResendAsync(client, challenge.VerificationId);
        var renewed = await ChallengeAsync(resend);
        renewed.VerificationId.ShouldBe(challenge.VerificationId);
        renewed.ExpiresAt.ShouldBe(challenge.ExpiresAt.AddMinutes(1));
        string freshCode = await RegistrationTestData.CodeAsync(factory, email, 2);
        freshCode.ShouldNotBe(oldCode);
        using var stale = await VerifyAsync(client, challenge.VerificationId, oldCode);
        await RejectedAsync(stale);
        await using (var db = Context())
        {
            var pending = await db.PendingRegistrations.SingleAsync(x => x.VerificationId == challenge.VerificationId);
            pending.FailedAttempts.ShouldBe(2); pending.Email.ShouldBe(email); pending.DisplayName.ShouldBe("Registration tester");
            BCrypt.Net.BCrypt.Verify(Password, pending.PasswordHash).ShouldBeTrue();
        }
        using var complete = await VerifyAsync(client, challenge.VerificationId, freshCode);
        complete.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    public async Task AUTH_17_Expired_Code_Is_Rejected_And_Only_Open_Tickets_Can_Resend(int minutes)
    {
        TestClock clock = new();
        await using BandUpApiFactory factory = new(environment, configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = Client(factory);
        string email = Email();
        using var start = await StartAsync(client, email);
        var challenge = await ChallengeAsync(start);
        string code = await RegistrationTestData.CodeAsync(factory, email);
        clock.Advance(TimeSpan.FromMinutes(minutes));
        using var expired = await VerifyAsync(client, challenge.VerificationId, code);
        await RejectedAsync(expired);
        using var resend = await ResendAsync(client, challenge.VerificationId);
        resend.StatusCode.ShouldBe(minutes == 10 ? HttpStatusCode.Accepted : HttpStatusCode.UnprocessableEntity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AUTH_17_Concurrent_Verification_Of_One_Or_Two_Tickets_Creates_One_User_And_Bonus(bool twoTickets)
    {
        TestClock clock = new();
        await using BandUpApiFactory factory = new(environment, configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using HttpClient client = Client(factory);
        string email = Email();
        using var first = await StartAsync(client, email);
        var a = await ChallengeAsync(first);
        string aCode = await RegistrationTestData.CodeAsync(factory, email);
        var b = a; string bCode = aCode;
        if (twoTickets)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            using var second = await StartAsync(client, email.ToUpperInvariant());
            b = await ChallengeAsync(second);
            bCode = await RegistrationTestData.CodeAsync(factory, email, 2);
        }
        var responses = await Task.WhenAll(VerifyAsync(client, a.VerificationId, aCode), VerifyAsync(client, b.VerificationId, bCode));
        try
        {
            responses.Count(x => x.StatusCode == HttpStatusCode.OK).ShouldBe(1, string.Join('\n', await Task.WhenAll(responses.Select(x => x.Content.ReadAsStringAsync()))));
            responses.Count(x => x.StatusCode == HttpStatusCode.UnprocessableEntity).ShouldBe(1);
            await using var db = Context();
            var user = await db.Users.SingleAsync(x => x.Email == email);
            (await db.CreditAccounts.CountAsync(x => x.UserId == user.Id)).ShouldBe(1);
            (await db.CreditLedger.CountAsync(x => x.UserId == user.Id)).ShouldBe(1);
            (await db.RefreshTokens.CountAsync(x => x.UserId == user.Id)).ShouldBe(1);
            var pending = await db.PendingRegistrations.Where(x => x.Email == email).ToListAsync();
            pending.Count(x => x.ConsumedAt != null).ShouldBe(1);
            pending.ShouldAllBe(x => x.PasswordHash == null && x.CodeMac == null);
            if (twoTickets) { pending.Count(x => x.InvalidatedAt != null).ShouldBe(1); }
        }
        finally { foreach (var response in responses) { response.Dispose(); } }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AUTH_17_Save_And_Commit_Failure_Roll_Back_And_Never_Send_Email_Or_Cookies(bool starting, bool failSave)
    {
        await using BandUpApiFactory healthy = new(environment);
        using HttpClient healthyClient = Client(healthy);
        string email = Email();
        RegistrationChallengeDto? challenge = null; string? code = null;
        if (!starting)
        {
            using var start = await StartAsync(healthyClient, email);
            challenge = await ChallengeAsync(start);
            code = await RegistrationTestData.CodeAsync(healthy, email);
        }
        await using BandUpApiFactory failing = new(environment, configureServices: services =>
        {
            services.RemoveAll<IUnitOfWork>();
            services.AddScoped<IUnitOfWork>(provider => new FailingUnitOfWork(provider.GetRequiredService<BandUpDbContext>(), failSave));
        });
        using HttpClient client = Client(failing);
        using var response = starting ? await StartAsync(client, email) : await VerifyAsync(client, challenge!.VerificationId, code!);
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("failure-marker");
        await DrainAsync(failing);
        failing.Services.GetRequiredService<InMemoryEmailSender>().Messages.Count(x => x.Subject != "Barrier").ShouldBe(0);
        await using (var db = Context())
        {
            (await db.Users.AnyAsync(x => x.Email == email)).ShouldBeFalse();
            if (starting) { (await db.PendingRegistrations.AnyAsync(x => x.Email == email)).ShouldBeFalse(); }
            else { (await db.PendingRegistrations.SingleAsync(x => x.Email == email)).ConsumedAt.ShouldBeNull(); }
        }
        if (!starting)
        {
            using var retry = await VerifyAsync(healthyClient, challenge!.VerificationId, code!);
            retry.StatusCode.ShouldBe(HttpStatusCode.OK);
            await using var db = Context();
            Guid id = (await db.Users.SingleAsync(x => x.Email == email)).Id;
            (await db.CreditLedger.CountAsync(x => x.UserId == id)).ShouldBe(1);
            (await db.RefreshTokens.CountAsync(x => x.UserId == id)).ShouldBe(1);
        }
    }

    [Theory]
    [InlineData("/api/auth/register")]
    [InlineData("/api/auth/register/email/verify")]
    [InlineData("/api/auth/register/email/resend")]
    public async Task AUTH_17_Input_Json_And_Csrf_Are_Required_Without_Cookie_Changes(string route)
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = Client(factory);
        using var invalid = await client.PostAsJsonAsync(route, new { email = "bad", password = "short", verificationId = Guid.Empty, code = "12345" });
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var plain = await client.PostAsync(route, new StringContent("{}", Encoding.UTF8, "text/plain"));
        plain.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        using var csrf = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(new { }) };
        csrf.Headers.Add("Cookie", "bu_rt=stale");
        using var denied = await client.SendAsync(csrf);
        denied.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        denied.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    [Fact]
    public async Task AUTH_17_Unknown_Tickets_Are_Generic_And_Legacy_Accounts_Are_Unchanged()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = Client(factory);
        using var unknown = await VerifyAsync(client, Guid.NewGuid(), "012345");
        await RejectedAsync(unknown);
        string email = Email();
        Guid id = await RegistrationTestData.SeedExistingUserAsync(factory, email, Password, "Legacy");
        using var duplicate = await StartAsync(client, email.ToUpperInvariant());
        duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password, captchaToken = "fake-captcha-token" });
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var db = Context();
        (await db.Users.FindAsync(id))!.EmailVerifiedAt.ShouldBeNull();
        (await db.PendingRegistrations.AnyAsync(x => x.Email == email)).ShouldBeFalse();
    }

    [Fact]
    public async Task AUTH_17_Redis_Request_Quotas_Are_Atomic_And_Independent_From_Login()
    {
        await using BandUpApiFactory factory = new(environment, overrides: new() { ["OtpLogin:RateLimitProvider"] = "Redis" });
        using HttpClient client = Client(factory);
        string email = Email();
        var responses = await Task.WhenAll(StartAsync(client, email), StartAsync(client, email.ToUpperInvariant()));
        try
        {
            responses.Count(x => x.StatusCode == HttpStatusCode.Accepted).ShouldBe(1);
            responses.Count(x => x.StatusCode == HttpStatusCode.TooManyRequests).ShouldBe(1);
            var challenge = await ChallengeAsync(responses.Single(x => x.StatusCode == HttpStatusCode.Accepted));
            string code = await RegistrationTestData.CodeAsync(factory, email);
            using var verified = await VerifyAsync(client, challenge.VerificationId, code);
            verified.StatusCode.ShouldBe(HttpStatusCode.OK);
            var loginLimits = factory.Services.GetRequiredService<BandUp.Application.Features.Identity.IOtpLoginRateLimiter>();
            (await loginLimits.AcquireRequestAsync(email, "192.0.2.45", default)).ShouldBe(BandUp.Application.Features.Identity.OtpLoginRateLimitDecision.Allowed);
        }
        finally { foreach (var response in responses) { response.Dispose(); } }
    }

    [Fact]
    public async Task AUTH_17_Store_Requires_Transaction_And_Reloads_Stale_Xmin_After_Locking()
    {
        await using BandUpApiFactory factory = new(environment);
        using HttpClient client = Client(factory);
        using var start = await StartAsync(client, Email());
        var challenge = await ChallengeAsync(start);
        await using var stale = Context();
        var tracked = await stale.PendingRegistrations.SingleAsync(x => x.VerificationId == challenge.VerificationId);
        var store = new EfRegistrationStore(stale);
        await Should.ThrowAsync<InvalidOperationException>(() => store.FindForUpdateAsync(challenge.VerificationId, default));
        await using (var other = Context())
        {
            var pending = await other.PendingRegistrations.SingleAsync(x => x.VerificationId == challenge.VerificationId);
            pending.RecordFailedAttempt(pending.CreatedAt);
            await other.SaveChangesAsync();
        }
        await using var transaction = await stale.Database.BeginTransactionAsync();
        var locked = await store.FindForUpdateAsync(challenge.VerificationId, default);
        locked.ShouldBeSameAs(tracked); locked!.FailedAttempts.ShouldBe(1);
        locked.RecordFailedAttempt(locked.UpdatedAt);
        await stale.SaveChangesAsync();
        await transaction.CommitAsync();
        await using var check = Context();
        (await check.PendingRegistrations.SingleAsync(x => x.VerificationId == challenge.VerificationId)).FailedAttempts.ShouldBe(2);
    }

    private BandUpDbContext Context() => BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
    private static string Email() => $"registration-{Guid.NewGuid():N}@example.test";
    private static HttpClient Client(BandUpApiFactory factory) => factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    private static Task<HttpResponseMessage> StartAsync(HttpClient client, string email) => client.PostAsJsonAsync(Root,
        new { email, password = Password, displayName = "Registration tester", captchaToken = "fake-captcha-token" });
    private static Task<HttpResponseMessage> VerifyAsync(HttpClient client, Guid verificationId, string code) => client.PostAsJsonAsync(Root + "/email/verify", new { verificationId, code });
    private static Task<HttpResponseMessage> ResendAsync(HttpClient client, Guid verificationId) => client.PostAsJsonAsync(Root + "/email/resend", new { verificationId, captchaToken = "fake-captcha-token" });
    private static async Task<RegistrationChallengeDto> ChallengeAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RegistrationChallengeDto>())!;
    }
    private static async Task RejectedAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("INVALID_REGISTRATION_CODE");
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }
    private static async Task DrainAsync(BandUpApiFactory factory)
    {
        factory.Services.GetRequiredService<EmailDeliveryQueue>().TryEnqueue(new("barrier@example.test", "Barrier", "done"), null).ShouldBeTrue();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!factory.Services.GetRequiredService<InMemoryEmailSender>().Messages.Any(x => x.Subject == "Barrier"))
        { await Task.Delay(10, timeout.Token); }
    }
    private sealed class FailingUnitOfWork(BandUpDbContext context, bool failSave) : IUnitOfWork
    {
        private readonly EfUnitOfWork _inner = new(context);
        public Task BeginTransactionAsync(CancellationToken cancellationToken) => _inner.BeginTransactionAsync(cancellationToken);
        public Task RollbackTransactionAsync(CancellationToken cancellationToken) => _inner.RollbackTransactionAsync(cancellationToken);
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken) => failSave ? Task.FromException<int>(new InvalidOperationException("failure-marker")) : _inner.SaveChangesAsync(cancellationToken);
        public Task CommitTransactionAsync(CancellationToken cancellationToken) => !failSave ? Task.FromException(new InvalidOperationException("failure-marker")) : _inner.CommitTransactionAsync(cancellationToken);
    }
}
