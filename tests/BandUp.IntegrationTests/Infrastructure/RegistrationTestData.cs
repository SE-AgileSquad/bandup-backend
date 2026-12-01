using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Identity.Registration;
using BandUp.Domain.Identity;
using BandUp.Infrastructure.Email;
using BandUp.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Shouldly;

namespace BandUp.IntegrationTests.Infrastructure;

public static class RegistrationTestData
{
    public static async Task<JsonElement> CompleteAsync(BandUpApiFactory factory, HttpClient client, HttpResponseMessage start)
    {
        start.StatusCode.ShouldBe(HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        var challenge = (await start.Content.ReadFromJsonAsync<RegistrationChallengeDto>())!;
        string email;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            email = await db.PendingRegistrations.Where(x => x.VerificationId == challenge.VerificationId)
                .Select(x => x.Email).SingleAsync();
        }
        string code = await CodeAsync(factory, email);
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/auth/register/email/verify")
        { Content = JsonContent.Create(new { challenge.VerificationId, code }) };
        request.Headers.Add("X-Requested-With", "bandup");
        using var verify = await client.SendAsync(request);
        verify.StatusCode.ShouldBe(HttpStatusCode.OK, await verify.Content.ReadAsStringAsync());
        return (await verify.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("user").Clone();
    }

    public static async Task<string> CodeAsync(BandUpApiFactory factory, string email, int count = 1)
    {
        var sender = factory.Services.GetRequiredService<InMemoryEmailSender>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var messages = sender.Messages.Where(x => string.Equals(x.To, email, StringComparison.OrdinalIgnoreCase) && x.Subject == "Verify your BandUp registration").ToArray();
            if (messages.Length >= count) { return Regex.Match(messages[^1].TextBody, "[0-9]{6}").Value; }
            await Task.Delay(10, timeout.Token);
        }
    }

    public static async Task<Guid> SeedExistingUserAsync(BandUpApiFactory factory, string email, string password, string name)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var user = User.Create(email, name, scope.ServiceProvider.GetRequiredService<IPasswordHasher>().Hash(password), clock.GetUtcNow());
        db.Users.Add(user);
        await scope.ServiceProvider.GetRequiredService<ICreditService>().OpenSignupAccountAsync(user.Id, CancellationToken.None);
        await db.SaveChangesAsync();
        return user.Id;
    }
}
