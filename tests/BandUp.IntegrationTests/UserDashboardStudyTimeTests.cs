using System.Net;
using System.Net.Http.Json;
using BandUp.Application.Features.Dashboard.User;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.IntegrationTests;

public sealed partial class UserDashboardTests
{
    private const string StudyTimeUrl = "/api/dashboard/study-time";
    private const string StudyActivityUrl = "/api/dashboard/study-activity";

    [Fact]
    public async Task Study_Time_Deduplicates_Concurrent_Retries_And_Tabs_And_Splits_Local_Days()
    {
        var owner = await SeedUserAsync();
        var other = await SeedUserAsync();
        DateTimeOffset monday = new(2026, 11, 29, 20, 30, 0, TimeSpan.Zero);
        var mondayDate = new DateOnly(2026, 11, 30);
        var clock = new TestClock();
        clock.Advance(monday.AddSeconds(-5) - clock.GetUtcNow());
        await using var factory = Factory(configure: services => services.AddSingleton<TimeProvider>(clock),
            studyTimeEnabled: true);
        using HttpClient client = Client(factory, owner);
        using HttpClient otherClient = Client(factory, other);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");

        Guid reading = Guid.NewGuid();
        Guid vocabulary = Guid.NewGuid();
        await HeartbeatAsync(client, reading, 1, "Reading");
        Assert.Equal(DashboardWidgetState.Empty, (await StudyTimeAsync(client)).StudyTime.State);
        clock.Advance(TimeSpan.FromSeconds(5));
        await HeartbeatAsync(client, vocabulary, 1, "Vocabulary");
        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.WhenAll(HeartbeatAsync(client, reading, 2, "Reading"), HeartbeatAsync(client, reading, 2, "Reading"));
        clock.Advance(TimeSpan.FromSeconds(5));
        await HeartbeatAsync(client, vocabulary, 2, "Vocabulary");
        await HeartbeatAsync(client, reading, 1, "Reading");

        DashboardStudyTimeResponse overlap = await StudyTimeAsync(client);
        Assert.Equal(mondayDate, overlap.Period.StartDate);
        Assert.Equal(15, overlap.StudyTime.Data!.TotalSeconds);
        Assert.Equal(new DashboardStudyDayDto(mondayDate, 15), overlap.StudyTime.Data.Days[0]);
        Assert.Equal(7, overlap.StudyTime.Data.Days.Count);
        Assert.Equal(DashboardWidgetState.Empty, (await StudyTimeAsync(otherClient)).StudyTime.State);

        clock.Advance(TimeSpan.FromMinutes(2));
        await HeartbeatAsync(client, reading, 3, "Reading");
        Assert.Equal(15, (await StudyTimeAsync(client)).StudyTime.Data!.TotalSeconds);
        clock.Advance(TimeSpan.FromSeconds(15));
        await HeartbeatAsync(client, reading, 5, "Reading");
        Assert.Equal(15, (await StudyTimeAsync(client)).StudyTime.Data!.TotalSeconds);
        clock.Advance(TimeSpan.FromSeconds(15));
        await HeartbeatAsync(client, reading, 6, "Reading");
        Assert.Equal(30, (await StudyTimeAsync(client)).StudyTime.Data!.TotalSeconds);

        Guid lesson = Guid.NewGuid();
        clock.Advance(monday.AddDays(1).AddSeconds(-5) - clock.GetUtcNow());
        await HeartbeatAsync(client, lesson, 1, "Lesson");
        clock.Advance(TimeSpan.FromSeconds(15));
        await HeartbeatAsync(client, lesson, 2, "Lesson");
        DashboardStudyTimeDto split = (await StudyTimeAsync(client)).StudyTime.Data!;
        Assert.Equal(45, split.TotalSeconds);
        Assert.Equal(35, split.Days[0].Seconds);
        Assert.Equal(10, split.Days[1].Seconds);
        Assert.True((await SummaryAsync(client)).Capabilities.StudyTimeTracking);
    }

    [Fact]
    public async Task Study_Activity_Requires_Authentication_And_Valid_Signals()
    {
        var owner = await SeedUserAsync();
        await using var factory = Factory();
        using HttpClient anonymous = factory.CreateClient();
        using HttpClient client = Client(factory, owner);
        using HttpResponseMessage denied = await anonymous.GetAsync(StudyTimeUrl, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        Guid sessionId = Guid.NewGuid();
        using HttpResponseMessage deniedWrite = await anonymous.PostAsJsonAsync(
            StudyActivityUrl, new { sessionId, sequence = 1, area = "Reading" }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedWrite.StatusCode);
        using HttpResponseMessage missingCsrf = await client.PostAsJsonAsync(
            StudyActivityUrl, new { sessionId, sequence = 1, area = "Reading" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);

        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        using HttpResponseMessage invalid = await client.PostAsJsonAsync(
            StudyActivityUrl, new { sessionId, sequence = 0, area = "Reading" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using HttpResponseMessage missingArea = await client.PostAsJsonAsync(StudyActivityUrl, new { sessionId, sequence = 1 }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missingArea.StatusCode);
        using HttpResponseMessage badZone = await client.GetAsync(StudyTimeUrl + "?timeZone=Bad%2FZone", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, badZone.StatusCode);

        await HeartbeatAsync(client, sessionId, 1, "Reading");
        using HttpResponseMessage conflict = await client.PostAsJsonAsync(
            StudyActivityUrl, new { sessionId, sequence = 2, area = "Vocabulary" }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(DashboardWidgetState.Empty, (await StudyTimeAsync(client)).StudyTime.State);
        Assert.False((await SummaryAsync(client)).Capabilities.StudyTimeTracking);
    }

    private static async Task HeartbeatAsync(HttpClient client, Guid sessionId, int sequence, string area)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(StudyActivityUrl, new { sessionId, sequence, area }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    private static async Task<DashboardStudyTimeResponse> StudyTimeAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.GetAsync(StudyTimeUrl + TehranQuery, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return await ReadExampleAsync<DashboardStudyTimeResponse>(response, null);
    }
}
