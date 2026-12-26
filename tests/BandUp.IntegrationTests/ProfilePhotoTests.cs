using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Media.Admin;
using BandUp.Domain.Identity;
using BandUp.Infrastructure.Media;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class ProfilePhotoTests(BandUpTestEnvironment environment)
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
    [Theory]
    [InlineData(Role.User)]
    [InlineData(Role.Admin)]
    [InlineData(Role.SuperAdmin)]
    public async Task Own_Photo_Can_Be_Uploaded_Replaced_And_Deleted_Without_Affecting_Another_User(Role role)
    {
        var images = new Images();
        await using var factory = Factory(images);
        using var owner = await ClientAsync(factory, role);
        using var other = await ClientAsync(factory, Role.User);
        (await owner.GetAsync("/api/profile/photo")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var first = await UploadAsync(owner);
        first.Url.ShouldBe("/api/profile/photo");
        foreach (string route in new[] { "/api/profile", "/api/auth/me" })
        {
            var profile = await owner.GetFromJsonAsync<JsonElement>(route);
            profile.GetProperty("photo").GetProperty("id").GetGuid().ShouldBe(first.Id);
            profile.GetRawText().ShouldNotContain("storageKey");
        }
        using var download = await owner.GetAsync(first.Url);
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        download.Headers.CacheControl!.NoStore.ShouldBeTrue();
        download.Headers.GetValues("X-Content-Type-Options").Single().ShouldBe("nosniff");
        (await download.Content.ReadAsByteArrayAsync()).ShouldBe(Png);
        (await other.GetAsync(first.Url)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var second = await UploadAsync(owner);
        second.Id.ShouldNotBe(first.Id);
        await CleanAsync(factory);
        await using (var db = Context())
        {
            (await db.MediaImages.AnyAsync(image => image.Id == second.Id)).ShouldBeTrue();
            (await db.MediaImages.AnyAsync(image => image.Id == first.Id)).ShouldBeFalse();
            db.Database.HasPendingModelChanges().ShouldBeFalse();
        }
        (await owner.GetAsync(first.Url)).StatusCode.ShouldBe(HttpStatusCode.OK);
        for (int repeat = 0; repeat < 2; repeat++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, first.Url) { Content = JsonContent.Create(new { }) };
            (await owner.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
        (await owner.GetAsync(first.Url)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await owner.GetFromJsonAsync<JsonElement>("/api/profile")).GetProperty("photo").ValueKind.ShouldBe(JsonValueKind.Null);
        await CleanAsync(factory);
        images.Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    [InlineData("DELETE")]
    public async Task Anonymous_And_Inactive_Accounts_Are_Rejected(string method)
    {
        await using var factory = Factory(new Images());
        using var anonymous = ContentTestData.CreateClient(factory);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/profile/photo");
        (await anonymous.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var inactive = await ClientAsync(factory, Role.User, false);
        using var denied = new HttpRequestMessage(new HttpMethod(method), "/api/profile/photo");
        (await inactive.SendAsync(denied)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Invalid_Files_And_Missing_Csrf_Header_Do_Not_Create_An_Image()
    {
        var images = new Images();
        await using var factory = Factory(images);
        using var client = await ClientAsync(factory, Role.User);
        using (var invalid = Form(new byte[50]))
        { (await client.PostAsync("/api/profile/photo", invalid)).StatusCode.ShouldBe(HttpStatusCode.BadRequest); }
        using (var large = Form(new byte[ImageFileInfo.MaxRequestBytes + 1]))
        { (await client.PostAsync("/api/profile/photo", large)).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge); }
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        using (var form = Form(Png))
        { (await client.PostAsync("/api/profile/photo", form)).StatusCode.ShouldBe(HttpStatusCode.BadRequest); }
        images.Files.ShouldBeEmpty();
    }

    [Fact]
    public async Task Upload_And_Database_Failures_Preserve_The_Previous_Photo_And_Orphans_Are_Cleaned()
    {
        var images = new Images();
        var failure = new Failure();
        await using var factory = Factory(images, failure);
        using var client = await ClientAsync(factory, Role.User);
        var first = await UploadAsync(client);
        images.Fail = true;
        using (var form = Form(Png))
        { (await client.PostAsync(first.Url, form)).StatusCode.ShouldBe(HttpStatusCode.BadGateway); }
        images.Fail = false;
        failure.Enabled = true;
        using (var form = Form(Png))
        { (await client.PostAsync(first.Url, form)).StatusCode.ShouldBe(HttpStatusCode.InternalServerError); }
        failure.Enabled = false;
        (await client.GetFromJsonAsync<JsonElement>("/api/profile")).GetProperty("photo").GetProperty("id").GetGuid().ShouldBe(first.Id);
        await CleanAsync(factory);
        (await client.GetAsync(first.Url)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Concurrent_Uploads_Finish_And_Keep_One_Current_Photo()
    {
        var images = new Images();
        await using var factory = Factory(images);
        using var client = await ClientAsync(factory, Role.User);
        var uploads = await Task.WhenAll(UploadAsync(client), UploadAsync(client)).WaitAsync(TimeSpan.FromSeconds(30));
        var current = (await client.GetFromJsonAsync<JsonElement>("/api/profile")).GetProperty("photo").GetProperty("id").GetGuid();
        uploads.ShouldContain(item => item.Id == current);
        await CleanAsync(factory);
        (await client.GetAsync("/api/profile/photo")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Migration_Preserves_Existing_Users_Without_Assigning_A_Photo()
    {
        string name = "profile_photo_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(environment.MigratedConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin)) { await create.ExecuteNonQueryAsync(); }
        try
        {
            string connection = new NpgsqlConnectionStringBuilder(environment.MigratedConnectionString) { Database = name }.ConnectionString;
            await using var db = BandUpTestEnvironment.CreateContext(connection);
            string[] migrations = db.Database.GetMigrations().ToArray();
            int index = Array.FindIndex(migrations, value => value.EndsWith("_AddUserProfilePhoto", StringComparison.Ordinal));
            index.ShouldBeGreaterThan(0);
            await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            Guid id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO identity.users (id, email, display_name, password_hash, role, is_active, created_at)
                VALUES ({id}, 'photo-migration@example.test', 'Existing User', 'preserved-hash', 'User', true, {now})
                """);
            await db.Database.MigrateAsync();
            var user = await db.Users.SingleAsync();
            user.Id.ShouldBe(id); user.PhotoId.ShouldBeNull();
            user.PasswordHash.ShouldBe("preserved-hash"); user.DisplayName.ShouldBe("Existing User");
            db.Database.HasPendingModelChanges().ShouldBeFalse();
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE {name} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private sealed class Images : IImageStorage
    {
        public ConcurrentDictionary<string, byte[]> Files { get; } = new();
        public bool Fail;
        public async Task UploadAsync(string key, Stream stream, string format, CancellationToken ct)
        {
            if (Fail) { throw new ImageStorageException("test storage failure"); }
            using var buffer = new MemoryStream(); await stream.CopyToAsync(buffer, ct); Files[key] = buffer.ToArray();
        }
        public Task<byte[]> DownloadAsync(string key, string format, CancellationToken ct) => Task.FromResult(Files[key]);
        public Task DeleteAsync(string key, CancellationToken ct) { Files.TryRemove(key, out _); return Task.CompletedTask; }
    }
    private sealed class Failure { public bool Enabled; }
    private sealed class FailingWork(EfUnitOfWork inner, Failure failure) : IUnitOfWork
    {
        public Task BeginTransactionAsync(CancellationToken ct) => inner.BeginTransactionAsync(ct);
        public Task<int> SaveChangesAsync(CancellationToken ct) => failure.Enabled ? throw new InvalidOperationException("test save failure") : inner.SaveChangesAsync(ct);
        public Task CommitTransactionAsync(CancellationToken ct) => inner.CommitTransactionAsync(ct);
        public Task RollbackTransactionAsync(CancellationToken ct) => inner.RollbackTransactionAsync(ct);
    }
    private BandUpApiFactory Factory(Images images, Failure? failure = null) => new(environment, configureServices: services =>
    {
        services.RemoveAll<IImageStorage>(); services.AddSingleton<IImageStorage>(images);
        if (failure is not null)
        {
            services.RemoveAll<IUnitOfWork>();
            services.AddScoped<IUnitOfWork>(provider => new FailingWork(new EfUnitOfWork(provider.GetRequiredService<BandUpDbContext>()), failure));
        }
    });
    private async Task<HttpClient> ClientAsync(BandUpApiFactory factory, Role role, bool active = true)
    {
        var user = User.Create($"photo-{Guid.NewGuid():N}@example.test", "Profile", "hash", DateTimeOffset.UtcNow);
        user.ChangeRole(role); if (!active) { user.Deactivate(); }
        await using var db = Context(); db.Users.Add(user); await db.SaveChangesAsync();
        var client = ContentTestData.CreateClient(factory);
        client.DefaultRequestHeaders.Add("Cookie", "bu_at=" + factory.Services.GetRequiredService<ITokenService>().CreateAccessToken(user.Id, role.ToString(), DateTimeOffset.UtcNow).Value);
        client.DefaultRequestHeaders.Add("X-Requested-With", "bandup"); return client;
    }
    private static MultipartFormDataContent Form(byte[] bytes)
    { var form = new MultipartFormDataContent(); form.Add(new ByteArrayContent(bytes), "file", "photo.png"); return form; }
    private static async Task<PhotoDetails> UploadAsync(HttpClient client)
    {
        using var form = Form(Png); using var response = await client.PostAsync("/api/profile/photo", form);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PhotoDetails>())!;
    }
    private sealed class FutureClock : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddHours(2); }
    private static Task<int> CleanAsync(BandUpApiFactory factory) => new ImageCleanupService(factory.Services.GetRequiredService<IServiceScopeFactory>(), new FutureClock(), NullLogger<ImageCleanupService>.Instance).CleanAsync(default);
    private BandUpDbContext Context() => BandUpTestEnvironment.CreateContext(environment.MigratedConnectionString);
}
