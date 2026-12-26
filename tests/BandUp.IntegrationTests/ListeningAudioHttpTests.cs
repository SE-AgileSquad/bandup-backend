using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Xml.Linq;
using BandUp.Api.Endpoints.Listening;
using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Application.Features.Listening;
using BandUp.Application.Features.Listening.Learner;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace BandUp.IntegrationTests;

/// <summary>Exercises the real Listening HTTP endpoints against a deterministic private audio adapter.</summary>
public sealed class ListeningAudioHttpTests
{
    private static readonly byte[] AudioBytes = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];
    private readonly Guid _attemptId = Guid.NewGuid();
    private readonly Guid _assetId = Guid.NewGuid();
    private readonly IDispatcher _dispatcher = Substitute.For<IDispatcher>();
    private readonly IListeningAudioReader _audio = Substitute.For<IListeningAudioReader>();

    public ListeningAudioHttpTests()
    {
        var metadata = new ListeningAudioMetadata(_assetId, "audio/mpeg", AudioBytes.Length, 5000, ListeningAudioStatus.Ready);
        _dispatcher.QueryAsync<GetListeningAudioQuery, ListeningAudioAccess>(
                Arg.Is<GetListeningAudioQuery>(query => query.AttemptId == _attemptId), Arg.Any<CancellationToken>())
            .Returns(call => Result<ListeningAudioAccess>.Success(new(metadata,
                call.Arg<GetListeningAudioQuery>().MetadataOnly ? null : _audio)));
        _dispatcher.QueryAsync<GetListeningAudioQuery, ListeningAudioAccess>(
                Arg.Is<GetListeningAudioQuery>(query => query.AttemptId != _attemptId), Arg.Any<CancellationToken>())
            .Returns(Result<ListeningAudioAccess>.Failure(Error.NotFound("Attempt not found.")));

        // The endpoint must never copy beyond the authorized length, including when a source exposes more bytes.
        _audio.OpenReadAsync(_assetId, Arg.Any<long>(), Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<Stream>(new MemoryStream(AudioBytes[(int)call.ArgAt<long>(1)..])));
    }

    [Fact]
    public async Task LST_03_Head_Reports_Metadata_And_Does_Not_Open_The_Stream()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        using var request = new HttpRequestMessage(HttpMethod.Head, AudioPath(_attemptId));
        request.Headers.TryAddWithoutValidation("Range", "bytes=1-3");
        using var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.AcceptRanges.ShouldBe(new[] { "bytes" });
        response.Content.Headers.ContentType!.MediaType.ShouldBe("audio/mpeg");
        response.Content.Headers.ContentLength.ShouldBe(AudioBytes.Length);
        response.Content.Headers.ContentRange.ShouldBeNull();
        (await response.Content.ReadAsByteArrayAsync()).ShouldBeEmpty();
        await _audio.DidNotReceiveWithAnyArgs().OpenReadAsync(default, default, default, default);
    }

    [Fact]
    public async Task LST_03_Full_Audio_Uses_200_And_The_Exact_Asset_Length()
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        using var response = await client.GetAsync(AudioPath(_attemptId));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentLength.ShouldBe(AudioBytes.Length);
        response.Content.Headers.ContentRange.ShouldBeNull();
        (await response.Content.ReadAsByteArrayAsync()).ShouldBe(AudioBytes);
        await _audio.Received(1).OpenReadAsync(_assetId, 0, AudioBytes.Length, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("bytes=2-4", 2, 4)]
    [InlineData("bytes=7-", 7, 9)]
    [InlineData("bytes=-3", 7, 9)]
    [InlineData("bytes=7-99", 7, 9)]
    [InlineData("bytes=-99", 0, 9)]
    public async Task LST_03_Byte_Ranges_Produce_206_With_Accurate_Headers_And_Bytes(string header, int start, int end)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        using var request = new HttpRequestMessage(HttpMethod.Get, AudioPath(_attemptId));
        request.Headers.TryAddWithoutValidation("Range", header);
        using var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.PartialContent);
        response.Headers.AcceptRanges.ShouldBe(new[] { "bytes" });
        response.Content.Headers.ContentRange!.ToString().ShouldBe($"bytes {start}-{end}/{AudioBytes.Length}");
        response.Content.Headers.ContentLength.ShouldBe(end - start + 1);
        (await response.Content.ReadAsByteArrayAsync()).ShouldBe(AudioBytes[start..(end + 1)]);
        await _audio.Received(1).OpenReadAsync(_assetId, start, end - start + 1, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("bytes=10-")]
    [InlineData("bytes=8-3")]
    [InlineData("bytes=-0")]
    [InlineData("items=0-2")]
    [InlineData("bytes=0-1,5-6")]
    [InlineData("bytes=9223372036854775808-")]
    public async Task LST_03_Invalid_Or_Unsupported_Ranges_Produce_416_Without_Opening_Storage(string header)
    {
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        using var request = new HttpRequestMessage(HttpMethod.Get, AudioPath(_attemptId));
        request.Headers.TryAddWithoutValidation("Range", header);
        using var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.RequestedRangeNotSatisfiable);
        response.Content.Headers.ContentRange!.ToString().ShouldBe($"bytes */{AudioBytes.Length}");
        (await response.Content.ReadAsByteArrayAsync()).ShouldBeEmpty();
        await _audio.DidNotReceiveWithAnyArgs().OpenReadAsync(default, default, default, default);
    }

    [Fact]
    public async Task LST_03_Authorization_Precedes_Range_Parsing_And_Storage_Access()
    {
        await using var app = await CreateAppAsync();
        using var anonymous = app.GetTestServer().CreateClient();
        using var authorized = CreateClient(app);
        using var request = new HttpRequestMessage(HttpMethod.Get, AudioPath(Guid.NewGuid()));
        request.Headers.TryAddWithoutValidation("Range", "bytes=99-");
        using var foreign = await authorized.SendAsync(request);
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreign.Content.Headers.ContentRange.ShouldBeNull();

        using var unauthenticated = await anonymous.GetAsync(AudioPath(_attemptId));
        unauthenticated.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await _audio.DidNotReceiveWithAnyArgs().OpenReadAsync(default, default, default, default);
    }

    [Fact]
    public async Task LST_03_Storage_Open_Failure_Returns_Problem_Details_Before_Audio_Headers_Are_Sent()
    {
        _audio.OpenReadAsync(_assetId, 2, 3, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<Stream>(new IOException("Private storage key")));
        await using var app = await CreateAppAsync();
        using var client = CreateClient(app);
        using var request = new HttpRequestMessage(HttpMethod.Get, AudioPath(_attemptId));
        request.Headers.TryAddWithoutValidation("Range", "bytes=2-4");
        using var response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        response.Content.Headers.ContentRange.ShouldBeNull();
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        string body = await response.Content.ReadAsStringAsync();
        body.ShouldContain("LISTENING_AUDIO_UNAVAILABLE");
        body.ShouldNotContain("Private storage key");
    }

    private async Task<WebApplication> CreateAppAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddRouting();
        builder.Services.AddAuthentication("ListeningTest")
            .AddScheme<AuthenticationSchemeOptions, TestSession>("ListeningTest", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddDataProtection();
        builder.Services.Configure<KeyManagementOptions>(options => options.XmlRepository = new TestKeyRepository());
        builder.Services.AddSingleton(_dispatcher);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        new ListeningAttemptEndpoints().MapEndpoints(app.MapGroup("/api/listening"));
        await app.StartAsync();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app)
    {
        HttpClient client = app.GetTestServer().CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Session", "authenticated");
        return client;
    }

    private static string AudioPath(Guid attemptId) => $"/api/listening/attempts/{attemptId}/audio";

    private sealed class TestKeyRepository : IXmlRepository
    {
        private readonly ConcurrentBag<XElement> _keys = [];

        public IReadOnlyCollection<XElement> GetAllElements() => _keys.Select(key => new XElement(key)).ToArray();

        public void StoreElement(XElement element, string friendlyName) => _keys.Add(new XElement(element));
    }

    private sealed class TestSession(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey("X-Test-Session"))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "test-learner")], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}
