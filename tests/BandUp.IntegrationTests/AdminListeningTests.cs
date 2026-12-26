using BandUp.Application.Features.Media.Admin;
using BandUp.Infrastructure.Listening;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Collections.Concurrent;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Admin;
using BandUp.Domain.Identity;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class AdminListeningTests(BandUpTestEnvironment environment)
{
    private const string Root = "/api/admin/listening/recordings";
    private static readonly byte[] AudioBytes = "ID3test-audio-bytes"u8.ToArray();
    [Fact]
    public async Task Admin_Publishes_Real_Content_Learner_Scores_Seven_And_Review_Survives_New_Version()
    {
        var audio = new AudioStorage();
        await using var factory = Factory(audio); using var client = ContentTestData.CreateClient(factory);
        var admin = await Actor(factory, client, Role.Admin);
        Guid version = await Create(client, admin);
        var fixture = new ListeningFixture();
        await Fill(client, admin, version, fixture.Recording);
        (await Send(client, admin, HttpMethod.Post, $"{Root}/{version}/publish", new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await ConfirmAndPublish(client, admin, version);
        (await Send(client, admin, HttpMethod.Put, $"{Root}/{version}", new { title = "Changed", part = 2, sourceNote = "Team" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var learner = await Actor(factory, client, Role.User);
        var preparedResponse = await Send(client, learner, HttpMethod.Post, "/api/listening/attempts", new { recordingVersionId = version });
        preparedResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
        var prepared = await preparedResponse.Content.ReadFromJsonAsync<JsonElement>(); Guid attempt = prepared.GetProperty("attemptId").GetGuid();
        var hidden = prepared.GetRawText(); hidden.ShouldNotContain("correctOptionId"); hidden.ShouldNotContain("acceptedAnswers"); hidden.ShouldNotContain("explanation");
        (await Send(client, learner, HttpMethod.Post, $"/api/listening/attempts/{attempt}/start", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var details = await Details(client, admin, version);
        var questions = details.GetProperty("questions").EnumerateArray().ToArray();
        for (int i = 0; i < 9; i++)
        {
            var q = questions[i]; Guid? option = q.GetProperty("correctOptionId").ValueKind == JsonValueKind.Null ? null : q.GetProperty("correctOptionId").GetGuid();
            if (i == 8)
            {
                option = q.GetProperty("options")[0].GetProperty("id").GetGuid();
            }

            string? text = option is null ? (i == 7 ? "wrong" : "3") : null;
            (await Send(client, learner, HttpMethod.Put, $"/api/listening/attempts/{attempt}/answers/{q.GetProperty("answerSlotId").GetGuid()}", new { selectedOptionId = option, text })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        var submitted = await Send(client, learner, HttpMethod.Post, $"/api/listening/attempts/{attempt}/submit", new { });
        var result = await submitted.Content.ReadFromJsonAsync<JsonElement>(); result.GetProperty("rawScore").GetInt32().ShouldBe(7);
        result.GetProperty("incorrectCount").GetInt32().ShouldBe(2); result.GetProperty("unansweredCount").GetInt32().ShouldBe(1);
        var revisionResponse = await Send(client, admin, HttpMethod.Post, $"{Root}/{version}/revisions", new { });
        revisionResponse.StatusCode.ShouldBe(HttpStatusCode.Created);
        Guid revision = (await revisionResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var revised = await Details(client, admin, revision);
        revised.GetProperty("version").GetInt32().ShouldBe(2);
        revised.GetProperty("questions")[0].GetProperty("answerSlotId").GetGuid().ShouldNotBe(questions[0].GetProperty("answerSlotId").GetGuid());
        await ConfirmAndPublish(client, admin, revision);
        (await Details(client, admin, version)).GetProperty("status").GetString().ShouldBe("Archived");
        (await Send(client, learner, HttpMethod.Post, "/api/listening/attempts", new { recordingVersionId = version })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        using var reviewRequest = ContentTestData.Get($"/api/listening/attempts/{attempt}/review", learner);
        var reviewResponse = await client.SendAsync(reviewRequest); reviewResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var review = await reviewResponse.Content.ReadFromJsonAsync<JsonElement>(); review.GetProperty("result").GetProperty("rawScore").GetInt32().ShouldBe(7);
        review.GetProperty("version").GetInt32().ShouldBe(1);
        using var audioRequest = ContentTestData.Get($"/api/listening/attempts/{attempt}/audio", learner); audioRequest.Headers.Add("Range", "bytes=1-3");
        var playback = await client.SendAsync(audioRequest); playback.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
        (await playback.Content.ReadAsByteArrayAsync()).ShouldBe(AudioBytes[1..4]);
        (await Send(client, admin, HttpMethod.Delete, $"{Root}/{version}", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }
    [Fact]
    public async Task Draft_Changes_Invalidate_Verification_And_Invalid_Transcript_Keys_And_Uploads_Are_Rejected()
    {
        await using var factory = Factory(new AudioStorage()); using var client = ContentTestData.CreateClient(factory); var admin = await Actor(factory, client, Role.SuperAdmin);
        Guid version = await Create(client, admin); var fixture = new ListeningFixture(); await Fill(client, admin, version, fixture.Recording);
        await VerifyAll(client, admin, version);
        (await Send(client, admin, HttpMethod.Put, $"{Root}/{version}/review-confirmation", new { confirmed = true })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var q = (await Details(client, admin, version)).GetProperty("questions")[1]; Guid slot = q.GetProperty("answerSlotId").GetGuid();
        (await Send(client, admin, HttpMethod.Put, $"{Root}/{version}/questions/{slot}", new { number = 2, type = "SentenceCompletion", prompt = "Cost ___", wordLimit = new { maxWords = 0, maxNumbers = 1 }, acceptedAnswers = new[] { "three" }, explanation = "Cost three", evidence = new { startMs = 2000, endMs = 3000 } })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Send(client, admin, HttpMethod.Put, $"{Root}/{version}/questions/{slot}/verification", new { isVerified = true })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var changed = await Details(client, admin, version); changed.GetProperty("finalReviewConfirmed").GetBoolean().ShouldBeFalse(); changed.GetProperty("questions")[1].GetProperty("isVerified").GetBoolean().ShouldBeFalse();
        (await Send(client, admin, HttpMethod.Put, $"{Root}/{version}/transcript", new { segments = new[] { new { order = 1, text = "one", startMs = 0, endMs = 2000 }, new { order = 2, text = "two", startMs = 1000, endMs = 3000 } } })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var request = ContentTestData.Send(HttpMethod.Post, $"{Root}/{version}/audio", admin, new { });
        var form = new MultipartFormDataContent(); form.Add(new ByteArrayContent("not audio"u8.ToArray()), "file", "fake.mp3"); request.Content = form;
        (await client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Send(client, admin, HttpMethod.Delete, $"{Root}/{version}", new { })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }
    [Fact]
    public async Task Audio_Failure_Preserves_Old_Asset_And_Retry_Replaces_It_And_Invalidates_Confirmations()
    {
        var audio = new AudioStorage(); await using var factory = Factory(audio); using var client = ContentTestData.CreateClient(factory); var admin = await Actor(factory, client, Role.Admin);
        Guid version = await Create(client, admin); await Fill(client, admin, version, new ListeningFixture().Recording); await VerifyAll(client, admin, version);
        Guid original = (await Details(client, admin, version)).GetProperty("audio").GetProperty("audioAssetId").GetGuid();
        audio.Fail = true; var failed = await Upload(client, admin, version); failed.GetProperty("status").GetString().ShouldBe("Failed");
        (await Details(client, admin, version)).GetProperty("audio").GetProperty("audioAssetId").GetGuid().ShouldBe(original);
        audio.Fail = false;
        (await Send(client, admin, HttpMethod.Post, $"{Root}/{version}/audio/{failed.GetProperty("audioAssetId").GetGuid()}/retry", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var changed = await Details(client, admin, version); changed.GetProperty("audio").GetProperty("audioAssetId").GetGuid().ShouldNotBe(original);
        changed.GetProperty("questions").EnumerateArray().All(q => !q.GetProperty("isVerified").GetBoolean()).ShouldBeTrue();
    }
    [Fact]
    public async Task Admin_Routes_Enforce_Roles_And_Expose_Filtered_Page_And_Swagger()
    {
        await using var factory = Factory(new AudioStorage()); using var client = ContentTestData.CreateClient(factory);
        (await client.GetAsync(Root)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var user = await Actor(factory, client, Role.User); using var denied = ContentTestData.Get(Root, user);
        (await client.SendAsync(denied)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var admin = await Actor(factory, client, Role.Admin); Guid version = await Create(client, admin);
        string title = (await Details(client, admin, version)).GetProperty("title").GetString()!;
        using var list = ContentTestData.Get($"{Root}?search={title}&status=Draft&part=2&page=1&pageSize=1", admin);
        var response = await client.SendAsync(list); response.StatusCode.ShouldBe(HttpStatusCode.OK); response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("totalCount").GetInt32().ShouldBe(1);
        var spec = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        spec.GetProperty("paths").GetProperty(Root + "/{versionId}/audio").GetProperty("post").GetProperty("requestBody").GetProperty("content").TryGetProperty("multipart/form-data", out _).ShouldBeTrue();
        spec.GetProperty("paths").GetProperty(Root + "/{versionId}").GetProperty("delete").GetProperty("parameters")
            .EnumerateArray().ShouldContain(p => p.GetProperty("name").GetString() == "X-Requested-With");
    }
    [Fact]
    public async Task Starting_An_Old_Version_Racing_With_Publication_Is_Serialized_And_Only_One_Version_Is_Published()
    {
        await using var factory = Factory(new AudioStorage()); using var client = ContentTestData.CreateClient(factory);
        var admin = await Actor(factory, client, Role.Admin); Guid original = await Create(client, admin);
        await Fill(client, admin, original, new ListeningFixture().Recording); await ConfirmAndPublish(client, admin, original);
        var learner = await Actor(factory, client, Role.User);
        var preparation = await Send(client, learner, HttpMethod.Post, "/api/listening/attempts", new { recordingVersionId = original });
        Guid attempt = (await preparation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("attemptId").GetGuid();
        var revisionResponse = await Send(client, admin, HttpMethod.Post, $"{Root}/{original}/revisions", new { });
        Guid revision = (await revisionResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await VerifyAll(client, admin, revision);
        await Send(client, admin, HttpMethod.Put, $"{Root}/{revision}/review-confirmation", new { confirmed = true });
        var results = await Task.WhenAll(
            Send(client, learner, HttpMethod.Post, $"/api/listening/attempts/{attempt}/start", new { }),
            Send(client, admin, HttpMethod.Post, $"{Root}/{revision}/publish", new { }));
        results[0].StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
        results[1].StatusCode.ShouldBe(HttpStatusCode.NoContent, await results[1].Content.ReadAsStringAsync());
        await using var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        Guid logical = (await Details(client, admin, original)).GetProperty("recordingId").GetGuid();
        (await db.ListeningRecordings.CountAsync(r => r.RecordingId == logical && r.Status == "Published")).ShouldBe(1);
        (await db.ListeningRecordings.SingleAsync(r => r.Id == original)).Status.ShouldBe("Archived");
    }

    [Fact]
    public async Task Retained_Transcript_Ids_Are_Stable_And_Cross_Version_Ids_Are_Rejected()
    {
        await using var factory = Factory(new AudioStorage()); using var client = ContentTestData.CreateClient(factory);
        var admin = await Actor(factory, client, Role.Admin); Guid version = await Create(client, admin);
        await Fill(client, admin, version, new ListeningFixture().Recording); await VerifyAll(client, admin, version);
        var segments = (await Details(client, admin, version)).GetProperty("transcript").EnumerateArray().ToArray();
        var response = await Send(client, admin, HttpMethod.Put, $"{Root}/{version}/transcript", new
        {
            segments = segments.Select(t => new { id = t.GetProperty("id").GetGuid(), order = t.GetProperty("order").GetInt32(), text = "Updated transcript", startMs = t.GetProperty("startMs").GetInt32(), endMs = t.GetProperty("endMs").GetInt32() })
        });
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var changed = await Details(client, admin, version);
        changed.GetProperty("transcript")[0].GetProperty("id").GetGuid().ShouldBe(segments[0].GetProperty("id").GetGuid());
        changed.GetProperty("questions").EnumerateArray().All(q => !q.GetProperty("isVerified").GetBoolean()).ShouldBeTrue();
        (await Send(client, admin, HttpMethod.Put, $"{Root}/{version}/transcript", new { segments = new[] { new { id = Guid.NewGuid(), order = 1, text = "Foreign", startMs = 0, endMs = 1000 } } })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Cover_Upload_Is_Private_And_Only_Published_Covers_Are_Visible_To_Learners()
    {
        await using var factory = Factory(new AudioStorage()); using var client = ContentTestData.CreateClient(factory);
        var admin = await Actor(factory, client, Role.Admin); Guid version = await Create(client, admin);
        var learner = await Actor(factory, client, Role.User);
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        using var request = ContentTestData.Send(HttpMethod.Post, $"{Root}/{version}/photo", admin, new { });
        var form = new MultipartFormDataContent(); form.Add(new ByteArrayContent(png), "file", "cover.png"); request.Content = form;
        (await client.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Details(client, admin, version)).GetProperty("coverImageId").GetGuid().ShouldNotBe(Guid.Empty);
        using (var hidden = ContentTestData.Get($"/api/listening/recordings/{version}/photo", learner))
        { (await client.SendAsync(hidden)).StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        await Fill(client, admin, version, new ListeningFixture().Recording); await ConfirmAndPublish(client, admin, version);
        using var published = ContentTestData.Get($"/api/listening/recordings/{version}/photo", learner);
        var response = await client.SendAsync(published); response.StatusCode.ShouldBe(HttpStatusCode.OK); response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await response.Content.ReadAsByteArrayAsync()).ShouldBe(png);
        (await Send(client, admin, HttpMethod.Delete, $"{Root}/{version}/photo", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Audio_Cleanup_Retains_Referenced_Assets_And_Retries_Orphan_Deletion()
    {
        var audio = new AudioStorage(); await using var factory = Factory(audio); using var client = ContentTestData.CreateClient(factory);
        var admin = await Actor(factory, client, Role.Admin); Guid version = await Create(client, admin);
        Guid referenced = (await Upload(client, admin, version)).GetProperty("audioAssetId").GetGuid();
        var orphan = BandUp.Domain.Listening.ListeningAudioAsset.Reserve("mp3", version, admin.Id, DateTimeOffset.UtcNow.AddDays(-2));
        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        {
            db.ListeningAudioAssets.Add(orphan); await db.SaveChangesAsync();
            await db.ListeningAudioAssets.Where(a => a.Id == referenced).ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, DateTimeOffset.UtcNow.AddDays(-2)));
        }
        var maintenance = new ListeningAudioMaintenance(factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, NullLogger<ListeningAudioMaintenance>.Instance);
        audio.FailDelete = true; await maintenance.SweepAsync(default);
        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString)) { (await db.ListeningAudioAssets.AnyAsync(a => a.Id == orphan.Id)).ShouldBeTrue(); }
        audio.FailDelete = false; await maintenance.SweepAsync(default);
        await using (var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString))
        { (await db.ListeningAudioAssets.AnyAsync(a => a.Id == orphan.Id)).ShouldBeFalse(); (await db.ListeningAudioAssets.AnyAsync(a => a.Id == referenced)).ShouldBeTrue(); }
    }

    [Fact]
    public async Task Original_Community_Radio_Mp3_Can_Be_Authored_Through_Admin_And_Submitted_As_Seven_Out_Of_Ten()
    {
        var demo = new DevelopmentListeningContent();
        var summary = (await demo.ListPublishedAsync(new(1, 20), null, default)).Items.Single();
        var source = (await demo.GetVersionAsync(summary.RecordingVersionId, default))!;
        await using var original = await demo.OpenReadAsync(source.Audio.AudioAssetId, 0, source.Audio.SizeBytes, default);
        using var buffer = new MemoryStream(); await original.CopyToAsync(buffer); byte[] originalBytes = buffer.ToArray();
        var storage = new AudioStorage { DurationMs = source.Audio.DurationMs };
        await using var factory = Factory(storage); using var client = ContentTestData.CreateClient(factory);
        var admin = await Actor(factory, client, Role.Admin); Guid version = await Create(client, admin);
        (await Send(client, admin, HttpMethod.Put, $"{Root}/{version}", new ListeningDetailsInput(source.Title, source.Part, source.Context, source.SourceNote, source.UsageBasis))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await Fill(client, admin, version, source, originalBytes); await ConfirmAndPublish(client, admin, version);
        var learner = await Actor(factory, client, Role.User);
        var prepared = await Send(client, learner, HttpMethod.Post, "/api/listening/attempts", new { recordingVersionId = version });
        Guid attempt = (await prepared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("attemptId").GetGuid();
        (await Send(client, learner, HttpMethod.Post, $"/api/listening/attempts/{attempt}/start", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var details = await Details(client, admin, version);
        foreach (var q in details.GetProperty("questions").EnumerateArray().Take(9))
        {
            int number = q.GetProperty("number").GetInt32();
            Guid? selected = null; string? text = null;
            if (q.GetProperty("type").GetString() == "SingleChoice")
            {
                var correct = q.GetProperty("correctOptionId").GetGuid();
                selected = number <= 7 ? correct : q.GetProperty("options").EnumerateArray().First(o => o.GetProperty("id").GetGuid() != correct).GetProperty("id").GetGuid();
            }
            else
            {
                text = number <= 7 ? q.GetProperty("acceptedAnswers")[0].GetString() : "wrong";
            }
            (await Send(client, learner, HttpMethod.Put, $"/api/listening/attempts/{attempt}/answers/{q.GetProperty("answerSlotId").GetGuid()}", new { selectedOptionId = selected, text })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        var submitted = await Send(client, learner, HttpMethod.Post, $"/api/listening/attempts/{attempt}/submit", new { });
        var result = await submitted.Content.ReadFromJsonAsync<JsonElement>();
        result.GetProperty("rawScore").GetInt32().ShouldBe(7); result.GetProperty("incorrectCount").GetInt32().ShouldBe(2); result.GetProperty("unansweredCount").GetInt32().ShouldBe(1);
        using var request = ContentTestData.Get($"/api/listening/attempts/{attempt}/audio", learner); request.Headers.Add("Range", "bytes=0-127");
        var playback = await client.SendAsync(request); playback.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
        (await playback.Content.ReadAsByteArrayAsync()).ShouldBe(originalBytes[..128]);
        details.GetProperty("audio").GetProperty("durationMs").GetInt32().ShouldBe(source.Audio.DurationMs);
    }

    private BandUpApiFactory Factory(AudioStorage audio) => new(environment, configureServices: s => { s.RemoveAll<IListeningAudioStorage>(); s.AddSingleton<IListeningAudioStorage>(audio); s.RemoveAll<IImageStorage>(); s.AddSingleton<IImageStorage>(new Images()); });
    private async Task<ContentTestData.TestUser> Actor(BandUpApiFactory factory, HttpClient client, Role role)
    {
        var user = await ContentTestData.RegisterAndLoginAsync(factory, client, "listening-admin");
        await using var db = BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
        (await db.Users.SingleAsync(u => u.Id == user.Id)).ChangeRole(role); await db.SaveChangesAsync();
        return await ContentTestData.LoginAgainAsync(client, user);
    }
    private static async Task<Guid> Create(HttpClient c, ContentTestData.TestUser actor)
    {
        var response = await Send(c, actor, HttpMethod.Post, Root, new { title = Guid.NewGuid().ToString("N"), part = 2, sourceNote = "BandUp team", usageBasis = "Original content" });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }
    private static async Task Fill(HttpClient c, ContentTestData.TestUser actor, Guid version, ListeningRecordingDefinition source, byte[]? audioBytes = null)
    {
        await Upload(c, actor, version, audioBytes);
        (await Send(c, actor, HttpMethod.Put, $"{Root}/{version}/transcript", new { segments = source.Transcript.Select(t => new { order = t.Order, text = t.Text, startMs = t.StartMs, endMs = t.EndMs }) })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        foreach (var q in source.Questions)
        {
            var response = await Send(c, actor, HttpMethod.Post, $"{Root}/{version}/questions", new { number = q.Number, type = q.Type.ToString(), prompt = q.Prompt, options = q.Options, correctOptionId = q.CorrectOptionId, wordLimit = q.WordLimit, acceptedAnswers = q.AcceptedAnswers, explanation = q.Explanation, evidence = q.Evidence });
            response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        }
    }
    private static async Task VerifyAll(HttpClient c, ContentTestData.TestUser actor, Guid version)
    {
        foreach (var q in (await Details(c, actor, version)).GetProperty("questions").EnumerateArray())
        {
            var response = await Send(c, actor, HttpMethod.Put, $"{Root}/{version}/questions/{q.GetProperty("answerSlotId").GetGuid()}/verification", new { isVerified = true });
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        }
    }
    private static async Task ConfirmAndPublish(HttpClient c, ContentTestData.TestUser actor, Guid version)
    {
        await VerifyAll(c, actor, version);
        (await Send(c, actor, HttpMethod.Put, $"{Root}/{version}/review-confirmation", new { confirmed = true })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var response = await Send(c, actor, HttpMethod.Post, $"{Root}/{version}/publish", new { }); response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
    }
    private static async Task<JsonElement> Upload(HttpClient c, ContentTestData.TestUser actor, Guid version, byte[]? audioBytes = null)
    {
        using var request = ContentTestData.Send(HttpMethod.Post, $"{Root}/{version}/audio", actor, new { });
        var form = new MultipartFormDataContent(); form.Add(new ByteArrayContent(audioBytes ?? AudioBytes), "file", "test.mp3"); request.Content = form;
        var response = await c.SendAsync(request); response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync()); return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<JsonElement> Details(HttpClient c, ContentTestData.TestUser actor, Guid version)
    { using var request = ContentTestData.Get($"{Root}/{version}", actor); var response = await c.SendAsync(request); response.EnsureSuccessStatusCode(); return await response.Content.ReadFromJsonAsync<JsonElement>(); }
    private static Task<HttpResponseMessage> Send(HttpClient c, ContentTestData.TestUser actor, HttpMethod method, string path, object body) => c.SendAsync(ContentTestData.Send(method, path, actor, body));
    private sealed class AudioStorage : IListeningAudioStorage
    {
        public int DurationMs { get; set; } = 120000;
        public bool Fail;
        public bool FailDelete;
        private readonly ConcurrentDictionary<string, byte[]> _files = new();
        public async Task<ListeningAudioInspection> UploadAsync(string key, string format, Stream bytes, CancellationToken ct)
        { using var data = new MemoryStream(); await bytes.CopyToAsync(data, ct); _files[key] = data.ToArray(); if (Fail) { throw new ListeningStorageException("Injected upload failure."); } return new("mp3", _files[key].Length, DurationMs); }
        public Task<ListeningAudioInspection> InspectAsync(string key, CancellationToken ct) => Task.FromResult(new ListeningAudioInspection("mp3", _files[key].Length, DurationMs));
        public Task<Stream> OpenReadAsync(string key, string format, long offset, long length, CancellationToken ct) => Task.FromResult<Stream>(new MemoryStream(_files[key].AsSpan((int)offset, (int)length).ToArray()));
        public Task DeleteAsync(string key, CancellationToken ct) { if (FailDelete) { throw new ListeningStorageException("Injected deletion failure."); } _files.TryRemove(key, out _); return Task.CompletedTask; }
    }
    private sealed class Images : IImageStorage
    {
        private readonly ConcurrentDictionary<string, byte[]> _files = new();
        public async Task UploadAsync(string key, Stream bytes, string format, CancellationToken ct) { using var data = new MemoryStream(); await bytes.CopyToAsync(data, ct); _files[key] = data.ToArray(); }
        public Task<byte[]> DownloadAsync(string key, string format, CancellationToken ct) => Task.FromResult(_files[key]);
        public Task DeleteAsync(string key, CancellationToken ct) { _files.TryRemove(key, out _); return Task.CompletedTask; }
    }

}
