using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Identity;
using BandUp.Domain.Billing;
using BandUp.Domain.Identity;
using BandUp.Infrastructure.Persistence;
using BandUp.Infrastructure.Security;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class UserProfileTests(BandUpTestEnvironment environment)
{
    private const string OldPassword = "OldPassword123!";
    private const string NewPassword = "NewPassword456!";
    private static readonly IPasswordHasher Hasher = new BcryptPasswordHasher();
    private static readonly string OldHash = Hasher.Hash(OldPassword);

    [Theory]
    [InlineData("GET", "/api/profile")]
    [InlineData("PATCH", "/api/profile")]
    [InlineData("POST", "/api/profile/change-password")]
    public async Task Profile_Requires_A_Session_And_Never_Caches_Responses(string method, string path)
    {
        await using var factory = new BandUpApiFactory(environment);
        using var client = ContentTestData.CreateClient(factory);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Theory]
    [InlineData(Role.User)]
    [InlineData(Role.Admin)]
    [InlineData(Role.SuperAdmin)]
    public async Task Profile_Read_And_Edit_Only_The_Current_Users_Name(Role role)
    {
        await using var factory = new BandUpApiFactory(environment);
        var owner = await SeedAsync(role);
        var other = await SeedAsync(Role.User);
        using var client = Client(factory, owner.User);
        using var before = await client.GetAsync("/api/profile");
        before.StatusCode.ShouldBe(HttpStatusCode.OK);
        before.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var profile = await before.Content.ReadFromJsonAsync<JsonElement>();
        profile.GetProperty("id").GetGuid().ShouldBe(owner.User.Id);
        profile.GetProperty("fullName").GetString().ShouldBe("Original Name");
        profile.GetProperty("email").GetString().ShouldBe(owner.User.Email);
        profile.GetProperty("creditBalance").GetInt32().ShouldBe(3);
        profile.TryGetProperty("passwordHash", out _).ShouldBeFalse();
        using var saved = await client.PatchAsJsonAsync("/api/profile", new
        {
            fullName = "  Sara Rahimi-Moradi  ", userId = other.User.Id,
            email = "replacement@example.test", role = "SuperAdmin", creditBalance = 999,
        });
        saved.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        saved.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var me = await client.GetFromJsonAsync<JsonElement>("/api/auth/me");
        me.GetProperty("displayName").GetString().ShouldBe("Sara Rahimi-Moradi");
        await using var db = CreateContext();
        var persisted = (await db.Users.FindAsync(owner.User.Id))!;
        persisted.Email.ShouldBe(owner.User.Email);
        persisted.Role.ShouldBe(role);
        persisted.PasswordHash.ShouldBe(OldHash);
        (await db.Users.FindAsync(other.User.Id))!.DisplayName.ShouldBe("Original Name");
        (await db.CreditAccounts.SingleAsync(account => account.UserId == owner.User.Id)).Balance.ShouldBe(3);
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("too-long")]
    public async Task Invalid_Name_Is_Not_Persisted(string name)
    {
        await using var factory = new BandUpApiFactory(environment);
        var seed = await SeedAsync();
        using var client = Client(factory, seed.User);
        using var response = await client.PatchAsJsonAsync("/api/profile", new { fullName = name == "too-long" ? new string('a', 61) : name });
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("fullName", out _).ShouldBeTrue();
        await using var db = CreateContext();
        (await db.Users.FindAsync(seed.User.Id))!.DisplayName.ShouldBe("Original Name");
    }

    [Theory]
    [InlineData("PATCH", "/api/profile")]
    [InlineData("POST", "/api/profile/change-password")]
    public async Task Profile_Mutations_Require_The_Csrf_Header(string method, string path)
    {
        await using var factory = new BandUpApiFactory(environment);
        var seed = await SeedAsync();
        using var client = Client(factory, seed.User);
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        { Content = JsonContent.Create(new { fullName = "Name", currentPassword = OldPassword, newPassword = NewPassword }) };
        using var response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("X-Requested-With", out _).ShouldBeTrue();
    }

    [Theory]
    [InlineData("wrong-current", "NewPassword456!", "currentPassword")]
    [InlineData("OldPassword123!", "short1", "newPassword")]
    [InlineData("OldPassword123!", "lettersOnly", "newPassword")]
    [InlineData("OldPassword123!", "OldPassword123!", "newPassword")]
    public async Task Invalid_Password_Change_Preserves_Credentials_And_Sessions(string current, string next, string field)
    {
        await using var factory = new BandUpApiFactory(environment);
        var seed = await SeedAsync();
        using var client = Client(factory, seed.User);
        using var response = await client.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = current, newPassword = next });
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty(field, out _).ShouldBeTrue();
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
        (await client.GetAsync("/api/profile")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await AssertUnchangedAsync(seed);
    }

    [Fact]
    public async Task Password_Change_Revokes_Owned_Credentials_Clears_Cookies_And_Requires_New_Password()
    {
        await using var factory = new BandUpApiFactory(environment);
        var seed = await SeedAsync();
        var other = await SeedAsync();
        using var client = Client(factory, seed.User);
        using var response = await client.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = OldPassword, newPassword = NewPassword });
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var cookies = response.Headers.GetValues("Set-Cookie").ToArray();
        cookies.ShouldContain(value => value.StartsWith("bu_at=;") && value.Contains("1970"));
        cookies.ShouldContain(value => value.StartsWith("bu_rt=;") && value.Contains("1970"));
        // Replaying the original access cookie fails even though this test client ignores deletion cookies.
        (await client.GetAsync("/api/profile")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await using var db = CreateContext();
        var changed = (await db.Users.FindAsync(seed.User.Id))!;
        Hasher.Verify(NewPassword, changed.PasswordHash).ShouldBeTrue();
        Hasher.Verify(OldPassword, changed.PasswordHash).ShouldBeFalse();
        (await db.RefreshTokens.Where(token => token.UserId == seed.User.Id).ToListAsync()).ShouldAllBe(token => token.RevokedAt != null);
        (await db.PasswordResetTokens.FindAsync(seed.ResetTokenId))!.InvalidatedAt.ShouldNotBeNull();
        (await db.PasswordResetChallenges.FindAsync(seed.OpenChallengeId))!.InvalidatedAt.ShouldNotBeNull();
        (await db.OtpLoginChallenges.FindAsync(seed.OtpId))!.InvalidatedAt.ShouldNotBeNull();
        await AssertUnchangedAsync(other);
        using var loginClient = ContentTestData.CreateClient(factory);
        using var oldLogin = await loginClient.PostAsJsonAsync("/api/auth/login", new { email = seed.User.Email, password = OldPassword, captchaToken = "fake-captcha-token" });
        oldLogin.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var newLogin = await loginClient.PostAsJsonAsync("/api/auth/login", new { email = seed.User.Email, password = NewPassword, captchaToken = "fake-captcha-token" });
        newLogin.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Failed_Access_Revocation_Rolls_Back_Password_And_Database_Credential_Changes()
    {
        var revocations = Substitute.For<IAccessTokenRevocationStore>();
        revocations.RevokeAsync(Arg.Any<Guid>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("Test revocation failure")));
        await using var factory = new BandUpApiFactory(environment, configureServices: services =>
        {
            services.RemoveAll<IAccessTokenRevocationStore>();
            services.AddSingleton(revocations);
        });
        var seed = await SeedAsync();
        using var client = Client(factory, seed.User);
        using var response = await client.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = OldPassword, newPassword = NewPassword });
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
        await AssertUnchangedAsync(seed);
    }

    [Fact]
    public async Task Password_Attempts_Are_Limited_Per_User_And_Do_Not_Block_Another_User()
    {
        await using var factory = new BandUpApiFactory(environment);
        var seed = await SeedAsync();
        using var client = Client(factory, seed.User);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using var invalid = await client.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = "WrongPassword1", newPassword = NewPassword });
            invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        using var secondSession = Client(factory, seed.User);
        using var limited = await secondSession.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = OldPassword, newPassword = NewPassword });
        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.ShouldNotBeNull();
        limited.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await limited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().ShouldBe("PASSWORD_CHANGE_RATE_LIMITED");
        var other = await SeedAsync();
        using var otherClient = Client(factory, other.User);
        using var otherResponse = await otherClient.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = "WrongPassword1", newPassword = NewPassword });
        otherResponse.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await AssertUnchangedAsync(seed);
    }

    [Fact]
    public async Task Concurrent_Password_Changes_Cannot_Both_Use_The_Same_Old_Password()
    {
        await using var factory = new BandUpApiFactory(environment);
        var seed = await SeedAsync();
        using var client = Client(factory, seed.User);
        var responses = await Task.WhenAll(new[] { NewPassword, "AnotherPassword789!" }.Select(next =>
            client.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = OldPassword, newPassword = next })));
        try
        {
            responses.Count(response => response.StatusCode == HttpStatusCode.NoContent).ShouldBe(1);
            responses.Count(response => response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized).ShouldBe(1);
        }
        finally { foreach (var response in responses) { response.Dispose(); } }
    }

    [Theory]
    [InlineData("GET", "/api/profile")]
    [InlineData("PATCH", "/api/profile")]
    [InlineData("POST", "/api/profile/change-password")]
    public async Task Inactive_Accounts_Cannot_Read_Or_Change_Their_Profile(string method, string path)
    {
        await using var factory = new BandUpApiFactory(environment);
        var seed = await SeedAsync();
        using var client = Client(factory, seed.User);
        await using (var db = CreateContext())
        {
            var user = (await db.Users.FindAsync(seed.User.Id))!;
            user.Deactivate();
            await db.SaveChangesAsync();
        }
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        { Content = method == "GET" ? null : JsonContent.Create(new { fullName = "Changed", currentPassword = OldPassword, newPassword = NewPassword }) };
        using var response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        await AssertUnchangedAsync(seed);
    }

    [Fact]
    public async Task Missing_Credit_Account_Is_Reported_As_Null_And_Swagger_Describes_Session_And_Csrf()
    {
        await using var factory = new BandUpApiFactory(environment);
        var seed = await SeedAsync();
        await using (var db = CreateContext())
        {
            await db.CreditAccounts.Where(account => account.UserId == seed.User.Id).ExecuteDeleteAsync();
        }
        using var client = Client(factory, seed.User);
        var profile = await client.GetFromJsonAsync<JsonElement>("/api/profile");
        profile.GetProperty("creditBalance").ValueKind.ShouldBe(JsonValueKind.Null);
        using var swagger = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        var paths = swagger.RootElement.GetProperty("paths");
        foreach (var (path, method) in new[] { ("/api/profile", "get"), ("/api/profile", "patch"), ("/api/profile/change-password", "post") })
        {
            var operation = paths.GetProperty(path).GetProperty(method);
            operation.GetProperty("security").GetArrayLength().ShouldBeGreaterThan(0);
            if (method != "get")
            {
                operation.GetProperty("parameters").EnumerateArray().ShouldContain(parameter =>
                    parameter.GetProperty("name").GetString() == "X-Requested-With" && parameter.GetProperty("required").GetBoolean());
            }
        }
    }

    [Fact]
    public async Task A_Long_Password_With_The_Same_Bcrypt_Prefix_Is_Not_An_Effective_Password_Change()
    {
        string prefix = new string('a', 71) + "1";
        string current = prefix + "old";
        string replacement = prefix + "new";
        string hash = Hasher.Hash(current);
        Hasher.Verify(replacement, hash).ShouldBeTrue();
        var user = User.Create($"profile-long-{Guid.NewGuid():N}@example.test", "Long password", hash, DateTimeOffset.UtcNow);
        await using (var db = CreateContext()) { db.Users.Add(user); await db.SaveChangesAsync(); }
        await using var factory = new BandUpApiFactory(environment);
        using var client = Client(factory, user);
        using var response = await client.PostAsJsonAsync("/api/profile/change-password", new { currentPassword = current, newPassword = replacement });
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("newPassword", out _).ShouldBeTrue();
        await using var verify = CreateContext();
        (await verify.Users.FindAsync(user.Id))!.PasswordHash.ShouldBe(hash);
    }

    private sealed record Seed(User User, Guid ResetTokenId, Guid OpenChallengeId, Guid OtpId);

    private async Task<Seed> SeedAsync(Role role = Role.User)
    {
        var now = DateTimeOffset.UtcNow.AddSeconds(-5);
        var user = User.Create($"profile-{Guid.NewGuid():N}@example.test", "Original Name", OldHash, now);
        user.ChangeRole(role);
        user.VerifyEmail(now);
        var consumed = PasswordResetChallenge.Issue(Guid.NewGuid(), user.Id, new string('a', 64), now, now.AddMinutes(10), 5);
        consumed.Consume(now);
        var token = PasswordResetToken.Issue(consumed, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), now, now.AddMinutes(5));
        var open = PasswordResetChallenge.Issue(Guid.NewGuid(), user.Id, new string('b', 64), now, now.AddMinutes(10), 5);
        var otp = OtpLoginChallenge.Issue(Guid.NewGuid(), user.Id, new string('c', 64), now, now.AddMinutes(10), 5);
        await using var db = CreateContext();
        db.AddRange(user, CreditAccount.Open(user.Id, 3, now), consumed, token, open, otp,
            RefreshToken.Issue(user.Id, Guid.NewGuid().ToString("N"), now, now.AddDays(1), "profile-test"));
        await db.SaveChangesAsync();
        return new(user, token.Id, open.Id, otp.Id);
    }

    private async Task AssertUnchangedAsync(Seed seed)
    {
        await using var db = CreateContext();
        (await db.Users.FindAsync(seed.User.Id))!.PasswordHash.ShouldBe(OldHash);
        (await db.RefreshTokens.Where(token => token.UserId == seed.User.Id).ToListAsync()).ShouldAllBe(token => token.RevokedAt == null);
        (await db.PasswordResetTokens.FindAsync(seed.ResetTokenId))!.InvalidatedAt.ShouldBeNull();
        (await db.PasswordResetChallenges.FindAsync(seed.OpenChallengeId))!.InvalidatedAt.ShouldBeNull();
        (await db.OtpLoginChallenges.FindAsync(seed.OtpId))!.InvalidatedAt.ShouldBeNull();
    }

    private static HttpClient Client(BandUpApiFactory factory, User user)
    {
        var token = factory.Services.GetRequiredService<ITokenService>().CreateAccessToken(user.Id, user.Role.ToString(), DateTimeOffset.UtcNow);
        var client = ContentTestData.CreateClient(factory);
        client.DefaultRequestHeaders.Add("Cookie", "bu_at=" + token.Value);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        return client;
    }
    private BandUpDbContext CreateContext() => BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
}
