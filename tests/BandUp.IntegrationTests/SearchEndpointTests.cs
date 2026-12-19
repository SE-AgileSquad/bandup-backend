using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Search;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class SearchEndpointTests(BandUpTestEnvironment environment)
{
    [Fact]
    public async Task RequiresSessionAndCookieCsrfHeader()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new BandUpApiFactory(environment);
        using var client = ContentTestData.CreateClient(factory);

        using var anonymous = await client.PostAsJsonAsync("/api/search", new { query = "birds" }, ct);
        await AssertProblemAsync(anonymous, HttpStatusCode.Unauthorized, "UNAUTHORIZED", ct);

        var user = await ContentTestData.RegisterAndLoginAsync(factory, client, "search-auth");
        using var missingHeader = new HttpRequestMessage(HttpMethod.Post, "/api/search") { Content = JsonContent.Create(new { query = "birds" }) };
        missingHeader.Headers.Add("Cookie", user.AccessCookie);
        using var rejected = await client.SendAsync(missingHeader, ct);
        await AssertProblemAsync(rejected, HttpStatusCode.BadRequest, "VALIDATION_ERROR", ct);
    }

    [Fact]
    public async Task MapsInvalidInputAndDisabledRetrievalToProblems()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new BandUpApiFactory(environment);
        using var client = ContentTestData.CreateClient(factory);
        var user = await ContentTestData.RegisterAndLoginAsync(factory, client, "search-validation");

        foreach (object input in new object[] { new { query = " " }, new { query = "birds", topK = 11 }, new { query = new string('x', 1025) } })
        {
            using var invalid = await SearchAsync(client, user, input, ct);
            await AssertProblemAsync(invalid, HttpStatusCode.BadRequest, "VALIDATION_ERROR", ct);
        }

        using var disabled = await SearchAsync(client, user, new { query = "birds" }, ct);
        await AssertProblemAsync(disabled, HttpStatusCode.ServiceUnavailable, "SEARCH_UNAVAILABLE", ct);
    }

    [Fact]
    public async Task MapsOverloadAndLimitsRequestsPerAccount()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new BandUpApiFactory(environment, configureServices: services =>
            services.AddScoped<ISearchRetrieval, BusyRetrieval>());
        using var client = ContentTestData.CreateClient(factory);
        var first = await ContentTestData.RegisterAndLoginAsync(factory, client, "search-first");
        var second = await ContentTestData.RegisterAndLoginAsync(factory, client, "search-second");
        for (int i = 0; i < 20; i++)
        {
            using var busy = await SearchAsync(client, first, new { query = "birds" }, ct);
            await AssertProblemAsync(busy, HttpStatusCode.ServiceUnavailable, "SEARCH_BUSY", ct);
        }

        using var limited = await SearchAsync(client, first, new { query = "birds" }, ct);
        await AssertProblemAsync(limited, HttpStatusCode.TooManyRequests, "SEARCH_RATE_LIMITED", ct);
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using var independent = await SearchAsync(client, second, new { query = "birds" }, ct);
        await AssertProblemAsync(independent, HttpStatusCode.ServiceUnavailable, "SEARCH_BUSY", ct);
    }

    [Fact]
    public async Task ReturnsOnlyPublishedCitationsWithARestrictedResponseShape()
    {
        var ct = TestContext.Current.CancellationToken;
        string database = await environment.CreateIsolatedMigratedDatabaseAsync(ct);
        var chunker = SearchPersistenceTests.Chunker;
        await using var factory = new BandUpApiFactory(environment, overrides: new()
        {
            ["ConnectionStrings:Default"] = database,
            ["AI:Retrieval:Search:Enabled"] = "true",
            ["AI:Retrieval:Embedding:Enabled"] = "true",
            ["AI:Retrieval:Embedding:ArtifactPath"] = "test-encoder",
        }, configureServices: services =>
        {
            services.AddSingleton<ISearchChunker>(chunker);
            services.AddScoped<ISearchQueryEncoder, TestQueryEncoder>();
            services.AddSingleton<IEmbeddingModel, TestQueryEncoder>();
        });
        using var client = ContentTestData.CreateClient(factory);
        var user = await ContentTestData.RegisterAndLoginAsync(factory, client, "search-publication");
        var published = await ContentTestData.SeedPublishedPassageAsync(factory.Services, user.Id, "Bird nesting lesson");
        var archived = await ContentTestData.SeedPublishedPassageAsync(factory.Services, user.Id, "Archived birds");
        var draft = await ContentTestData.SeedDraftPassageAsync(factory.Services, user.Id, "Draft birds");

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            var authority = sp.GetRequiredService<ISearchProcessingAuthority>();
            var active = Assert.IsType<ActiveSearchVersion>(await authority.TryActivateAsync(null, ct));
            var sources = sp.GetRequiredService<ISearchSourceReader>();
            var store = sp.GetRequiredService<ISearchIndexStore>();
            foreach (Guid id in new[] { published.PassageId, archived.PassageId })
            {
                var source = Assert.IsType<SearchSourceSnapshot>(await sources.ReadAsync(new(SearchSourceKind.ReadingPassage, id), ct));
                var chunks = chunker.Chunk(source, ct).Select(chunk => new EmbeddedSearchChunk(chunk, TestVector())).ToArray();
                Assert.Equal(SearchReplacementResult.Replaced, await store.ReplaceAsync(source, active, chunks, ct));
            }
            var db = sp.GetRequiredService<BandUpDbContext>();
            var hidden = await db.Passages.SingleAsync(passage => passage.Id == archived.PassageId, ct);
            hidden.Archive();
            await db.SaveChangesAsync(ct);
        }

        using var response = await SearchAsync(client, user, new { query = "birds build nests" }, ct);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var items = json.GetProperty("items").EnumerateArray().ToArray();
        var body = Assert.Single(items, item => item.GetProperty("citation").GetProperty("field").GetString() == "body");
        Assert.Equal("Birds build nests in spring.", body.GetProperty("text").GetString());
        Assert.Equal(1, body.GetProperty("sourceRevision").GetInt32());
        Assert.Equal(0, body.GetProperty("citation").GetProperty("start").GetInt32());
        Assert.Equal("Birds build nests in spring.".Length, body.GetProperty("citation").GetProperty("length").GetInt32());
        Assert.All(items, item =>
        {
            Assert.Equal(published.PassageId, item.GetProperty("sourceId").GetGuid());
            Assert.Equal("readingPassage", item.GetProperty("sourceKind").GetString());
            Assert.Equal(5, item.EnumerateObject().Count());
            Assert.DoesNotContain("The first sentence says so.", item.GetProperty("text").GetString());
        });
        Assert.DoesNotContain(items, item => item.GetProperty("sourceId").GetGuid() == draft);

        using var spoofed = await SearchAsync(client, user, new { query = "birds", userId = Guid.NewGuid() }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, spoofed.StatusCode);
    }

    private static async Task<HttpResponseMessage> SearchAsync(HttpClient client, ContentTestData.TestUser user,
        object input, CancellationToken ct)
    {
        using var request = ContentTestData.Send(HttpMethod.Post, "/api/search", user, input);
        return await client.SendAsync(request, ct);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, CancellationToken ct)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        Assert.Equal(code, body.GetProperty("code").GetString());
    }

    private static float[] TestVector()
    {
        var vector = new float[384];
        vector[0] = 1;
        return vector;
    }

    private sealed class BusyRetrieval : ISearchRetrieval
    {
        public Task<SearchRetrievalResult> RetrieveAsync(string query, int topK = 5, CancellationToken cancellationToken = default) =>
            throw new InferenceCapacityExceededException();
    }

    private sealed class TestQueryEncoder : ISearchQueryEncoder, IEmbeddingModel
    {
        public SearchIndexVersion Version => SearchPersistenceTests.Chunker.Version;
        public int Dimensions => 384;
        public void Validate(string query, int maxTokens, CancellationToken ct) { }
        public Task<float[]> EmbedAsync(string query, CancellationToken ct) => Task.FromResult(TestVector());
        public Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct) =>
            Task.FromResult(texts.Select(_ => TestVector()).ToArray());
    }
}
