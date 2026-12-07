using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Identity;
using BandUp.Application.Features.Media.Admin;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Domain.Media;
using BandUp.Domain.Writing;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class LearnerPhotoTests(BandUpTestEnvironment environment)
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    [Theory]
    [InlineData(PhotoOwner.Passage)]
    [InlineData(PhotoOwner.Lesson)]
    [InlineData(PhotoOwner.WritingPrompt)]
    public async Task Admin_Upload_Becomes_Readable_By_Learners_After_Publication_And_Is_In_The_Catalog(PhotoOwner owner)
    {
        var images = new FakeImages();
        await using var factory = Factory(images);
        var admin = await UserAsync(Role.Admin);
        var learner = await UserAsync(Role.User);
        var seed = await SeedAsync(owner, admin.Id, "Draft", false, images);
        using var editor = Client(factory, admin);
        using var client = Client(factory, learner);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(Png), "file", "test.png");
        using var uploaded = await editor.PostAsync(seed.AdminPath + "/photo", form);
        uploaded.StatusCode.ShouldBe(HttpStatusCode.OK, await uploaded.Content.ReadAsStringAsync());
        var metadata = await uploaded.Content.ReadFromJsonAsync<PhotoDetails>();
        (await client.GetAsync(seed.PhotoPath)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var publish = await editor.PostAsJsonAsync(seed.AdminPath + "/publish", new { reviewConfirmed = true });
        publish.StatusCode.ShouldBe(HttpStatusCode.NoContent, await publish.Content.ReadAsStringAsync());
        var catalog = await client.GetFromJsonAsync<JsonElement>(seed.ListPath);
        var item = catalog.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == seed.Id);
        var photo = item.GetProperty("photo");
        photo.GetProperty("id").GetGuid().ShouldBe(metadata!.Id);
        photo.GetProperty("url").GetString().ShouldBe(seed.PhotoPath);
        photo.GetProperty("contentType").GetString().ShouldBe("image/png");
        photo.GetProperty("sizeBytes").GetInt64().ShouldBe(Png.Length);
        photo.EnumerateObject().Count().ShouldBe(4);
        photo.GetRawText().ShouldNotContain("/admin/");
        photo.GetRawText().ShouldNotContain("storageKey");
        if (seed.DetailPath is { } detailPath)
        {
            var detail = await client.GetFromJsonAsync<JsonElement>(detailPath);
            detail.GetProperty("photo").GetProperty("id").GetGuid().ShouldBe(metadata.Id);
            detail.GetProperty("photo").GetProperty("url").GetString().ShouldBe(seed.PhotoPath);
        }
        using var download = await client.GetAsync(photo.GetProperty("url").GetString());
        download.StatusCode.ShouldBe(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());
        (await download.Content.ReadAsByteArrayAsync()).ShouldBe(Png);
        download.Content.Headers.ContentType!.MediaType.ShouldBe("image/png");
        AssertPrivate(download);
        // Existing admin authorization is not weakened by the new read route.
        (await client.GetAsync(seed.AdminPath + "/photo")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await using var db = CreateContext();
        db.Database.HasPendingModelChanges().ShouldBeFalse();
    }

    [Theory]
    [InlineData(PhotoOwner.Passage, "Draft")]
    [InlineData(PhotoOwner.Passage, "Archived")]
    [InlineData(PhotoOwner.Passage, "NoPhoto")]
    [InlineData(PhotoOwner.Lesson, "Draft")]
    [InlineData(PhotoOwner.Lesson, "Archived")]
    [InlineData(PhotoOwner.Lesson, "NoPhoto")]
    [InlineData(PhotoOwner.WritingPrompt, "Draft")]
    [InlineData(PhotoOwner.WritingPrompt, "Archived")]
    [InlineData(PhotoOwner.WritingPrompt, "NoPhoto")]
    public async Task Unavailable_Or_Absent_Photos_Return_404_Without_Contacting_Storage(PhotoOwner owner, string state)
    {
        var images = new FakeImages();
        await using var factory = Factory(images);
        var user = await UserAsync(Role.User);
        var seed = await SeedAsync(owner, user.Id, state == "NoPhoto" ? "Published" : state, state != "NoPhoto", images);
        using var client = Client(factory, user);
        using var response = await client.GetAsync(seed.PhotoPath);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        AssertPrivate(response);
        images.Downloads.ShouldBe(0);
        using var missing = await client.GetAsync(seed.PhotoPath.Replace(seed.Id.ToString(), Guid.NewGuid().ToString()));
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var catalog = await client.GetFromJsonAsync<JsonElement>(seed.ListPath);
        var matches = catalog.GetProperty("items").EnumerateArray().Where(row => row.GetProperty("id").GetGuid() == seed.Id).ToArray();
        if (state == "NoPhoto")
        {
            matches.Single().GetProperty("photo").ValueKind.ShouldBe(JsonValueKind.Null);
            if (seed.DetailPath is { } detail)
            {
                (await client.GetFromJsonAsync<JsonElement>(detail)).GetProperty("photo").ValueKind.ShouldBe(JsonValueKind.Null);
            }
        }
        else { matches.ShouldBeEmpty(); }
    }

    [Theory]
    [InlineData(PhotoOwner.Passage, false)]
    [InlineData(PhotoOwner.Lesson, false)]
    [InlineData(PhotoOwner.WritingPrompt, false)]
    [InlineData(PhotoOwner.Passage, true)]
    [InlineData(PhotoOwner.Lesson, true)]
    [InlineData(PhotoOwner.WritingPrompt, true)]
    public async Task Anonymous_And_Inactive_Accounts_Cannot_Read_Photos(PhotoOwner owner, bool inactive)
    {
        var images = new FakeImages();
        await using var factory = Factory(images);
        var user = await UserAsync(Role.User);
        var seed = await SeedAsync(owner, user.Id, "Published", true, images);
        using var client = inactive ? Client(factory, user) : ContentTestData.CreateClient(factory);
        if (inactive)
        {
            await using var db = CreateContext();
            (await db.Users.FindAsync(user.Id))!.Deactivate();
            await db.SaveChangesAsync();
        }
        using var response = await client.GetAsync(seed.PhotoPath);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        AssertPrivate(response);
        images.Downloads.ShouldBe(0);
    }

    [Theory]
    [InlineData(PhotoOwner.Passage)]
    [InlineData(PhotoOwner.Lesson)]
    [InlineData(PhotoOwner.WritingPrompt)]
    public async Task Storage_Failure_Returns_A_Safe_502_And_Preserves_The_Association(PhotoOwner owner)
    {
        var images = new FakeImages { FailDownload = true };
        await using var factory = Factory(images);
        var user = await UserAsync(Role.User);
        var seed = await SeedAsync(owner, user.Id, "Published", true, images);
        using var client = Client(factory, user);
        using var response = await client.GetAsync(seed.PhotoPath);
        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        AssertPrivate(response);
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("IMAGE_STORAGE_UNAVAILABLE");
        body.ShouldNotContain("SECRET_PROVIDER_ERROR");
        var catalog = await client.GetFromJsonAsync<JsonElement>(seed.ListPath);
        catalog.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == seed.Id)
            .GetProperty("photo").ValueKind.ShouldBe(JsonValueKind.Object);
    }

    [Fact]
    public async Task An_Ineligible_Legacy_Published_Writing_Prompt_Does_Not_Expose_Its_Image()
    {
        var images = new FakeImages();
        await using var factory = Factory(images);
        var user = await UserAsync(Role.User);
        var seed = await SeedAsync(PhotoOwner.WritingPrompt, user.Id, "Published", true, images);
        await using (var db = CreateContext())
        {
            await db.WritingPrompts.Where(prompt => prompt.Id == seed.Id).ExecuteUpdateAsync(setters => setters.SetProperty(prompt => prompt.MinWords, 150));
        }
        using var client = Client(factory, user);
        (await client.GetAsync(seed.PhotoPath)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var catalog = await client.GetFromJsonAsync<JsonElement>(seed.ListPath);
        catalog.GetProperty("items").EnumerateArray().ShouldNotContain(row => row.GetProperty("id").GetGuid() == seed.Id);
        images.Downloads.ShouldBe(0);
    }

    [Fact]
    public async Task Learner_Photo_Routes_Expose_Required_Ids_In_Swagger()
    {
        await using var factory = Factory(new FakeImages());
        using var client = ContentTestData.CreateClient(factory);
        var spec = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        foreach (var (path, id) in new[]
        {
            ("/api/reading/passages/{passageId}/photo", "passageId"),
            ("/api/lessons/{lessonId}/photo", "lessonId"),
            ("/api/writing/prompts/{promptId}/photo", "promptId"),
        })
        {
            var get = spec.GetProperty("paths").GetProperty(path).GetProperty("get");
            get.GetProperty("security").GetArrayLength().ShouldBeGreaterThan(0);
            get.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("image/png")
                .GetProperty("schema").GetProperty("format").GetString().ShouldBe("binary");
            var parameter = get.GetProperty("parameters").EnumerateArray().Single(row => row.GetProperty("name").GetString() == id);
            parameter.GetProperty("required").GetBoolean().ShouldBeTrue();
            parameter.GetProperty("schema").GetProperty("format").GetString().ShouldBe("uuid");
        }
    }

    private sealed record Seed(Guid Id, string AdminPath, string PhotoPath, string ListPath, string? DetailPath);
    private async Task<Seed> SeedAsync(PhotoOwner owner, Guid authorId, string state, bool withPhoto, FakeImages images)
    {
        var now = DateTimeOffset.UtcNow;
        var image = withPhoto ? MediaImage.Reserve("png", "image/png", Png.Length, authorId, now) : null;
        if (image is not null) { images.Files[image.StorageKey] = Png; }
        string title = Guid.NewGuid().ToString("N");
        object entity;
        Seed result;
        switch (owner)
        {
            case PhotoOwner.Passage:
                var passage = Passage.CreateDraft(title, "Some gardens received funding.", "Test source", "Original", authorId);
                var question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "Some gardens received funding.", 1);
                question.SetAnswerKey("True");
                question.SetExplanation("Confirmed by the text.", "Some gardens received funding.");
                question.VerifyAnswerKey(authorId, now);
                passage.SetPhoto(image?.Id);
                if (state != "Draft") { passage.Publish(now); }
                if (state == "Archived") { passage.Archive(); }
                entity = passage;
                result = new(passage.Id, $"/api/admin/passages/{passage.Id}", $"/api/reading/passages/{passage.Id}/photo", "/api/reading/passages?pageSize=100", $"/api/reading/passages/{passage.Id}");
                break;
            case PhotoOwner.Lesson:
                var lesson = Lesson.CreateDraft(title, "Lesson body", QuestionType.TrueFalseNotGiven, -100);
                lesson.AddExample("Evidence", "Equivalent", 1);
                lesson.SetPhoto(image?.Id);
                if (state != "Draft") { lesson.Publish(); }
                if (state == "Archived") { lesson.Archive(); }
                entity = lesson;
                result = new(lesson.Id, $"/api/admin/lessons/{lesson.Id}", $"/api/lessons/{lesson.Id}/photo", "/api/lessons?pageSize=100", $"/api/lessons/{lesson.Id}");
                break;
            default:
                var prompt = WritingPrompt.CreateDraft(title, "Discuss transport.", "Opinion essay", 100, 350, authorId, now);
                prompt.SetPhoto(image?.Id, now);
                if (state != "Draft") { prompt.Publish(now); }
                if (state == "Archived") { prompt.Archive(now); }
                entity = prompt;
                result = new(prompt.Id, $"/api/admin/writing-prompts/{prompt.Id}", $"/api/writing/prompts/{prompt.Id}/photo", "/api/writing/prompts", null);
                break;
        }
        await using var db = CreateContext();
        if (image is not null) { db.MediaImages.Add(image); }
        db.Add(entity);
        await db.SaveChangesAsync();
        return result;
    }

    private async Task<User> UserAsync(Role role)
    {
        var user = User.Create($"photo-{Guid.NewGuid():N}@example.test", "Photo learner", "hash", DateTimeOffset.UtcNow);
        user.ChangeRole(role);
        await using var db = CreateContext();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }
    private BandUpDbContext CreateContext() => BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
    private BandUpApiFactory Factory(FakeImages images) => new(environment, configureServices: services =>
    { services.RemoveAll<IImageStorage>(); services.AddSingleton<IImageStorage>(images); });
    private static HttpClient Client(BandUpApiFactory factory, User user)
    {
        var client = ContentTestData.CreateClient(factory);
        var token = factory.Services.GetRequiredService<ITokenService>().CreateAccessToken(user.Id, user.Role.ToString(), DateTimeOffset.UtcNow);
        client.DefaultRequestHeaders.Add("Cookie", "bu_at=" + token.Value);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup");
        return client;
    }
    private static void AssertPrivate(HttpResponseMessage response)
    {
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        response.Headers.CacheControl.Private.ShouldBeTrue();
        response.Headers.GetValues("X-Content-Type-Options").Single().ShouldBe("nosniff");
    }
    private sealed class FakeImages : IImageStorage
    {
        public ConcurrentDictionary<string, byte[]> Files { get; } = new();
        public int Downloads;
        public bool FailDownload { get; init; }
        public async Task UploadAsync(string key, Stream stream, string format, CancellationToken ct)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            Files[key] = buffer.ToArray();
        }
        public Task<byte[]> DownloadAsync(string key, string format, CancellationToken ct)
        {
            Interlocked.Increment(ref Downloads);
            if (FailDownload) { throw new ImageStorageException("SECRET_PROVIDER_ERROR"); }
            return Task.FromResult(Files[key]);
        }
        public Task DeleteAsync(string key, CancellationToken ct) { Files.TryRemove(key, out _); return Task.CompletedTask; }
    }
}
