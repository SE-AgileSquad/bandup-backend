using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BandUp.Application.Abstractions;
using BandUp.Application.Features.Assistant;
using BandUp.Application.Features.Search;
using BandUp.Domain.Content;
using BandUp.Domain.Exams;
using BandUp.Domain.Learning;
using BandUp.Infrastructure.Persistence;
using BandUp.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BandUp.IntegrationTests;

[Collection(BandUpCollection.Name)]
public sealed class AssistantEndpointTests(BandUpTestEnvironment environment)
{
    private const string Route = "/api/assistant/ask";
    private const string Question = "What does this passage say about bird nests in spring? This is a TFNG question.";
    private const string Quote = "Birds build nests in spring.";
    private const string RawAnswer = "synthetic-learner-raw-answer";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DisabledAndUnauthorizedRequestsNeverCallProvider()
    {
        var model = new Model((_, _) => throw new InvalidOperationException("Unexpected provider call."));
        await using var factory = Factory(model, enabled: false);
        using var client = ContentTestData.CreateClient(factory);
        using var anonymous = await client.PostAsJsonAsync(Route, new { question = Question }, Ct);
        await ProblemAsync(anonymous, HttpStatusCode.Unauthorized, "UNAUTHORIZED");
        var learner = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-disabled");
        using var disabled = await AskAsync(client, learner);
        await ProblemAsync(disabled, HttpStatusCode.ServiceUnavailable, "ASSISTANT_UNAVAILABLE");
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task AuthenticatedValidationRejectsCsrfSpoofedIdentityMalformedJsonAndOversizedBodies()
    {
        var model = new Model((_, _) => throw new InvalidOperationException("Unexpected provider call."));
        await using var factory = Factory(model);
        using var client = ContentTestData.CreateClient(factory);
        var learner = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-validation");
        using (var missingHeader = new HttpRequestMessage(HttpMethod.Post, Route)
            { Content = JsonContent.Create(new { question = Question }) })
        {
            missingHeader.Headers.Add("Cookie", learner.AccessCookie);
            using var response = await client.SendAsync(missingHeader, Ct);
            await ProblemAsync(response, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
        }

        foreach (var (body, media, status, code) in new[]
        {
            ("{}", "text/plain", HttpStatusCode.UnsupportedMediaType, "VALIDATION_ERROR"),
            ("{}", "application/json; charset=utf-16", HttpStatusCode.UnsupportedMediaType, "VALIDATION_ERROR"),
            ("{", "application/json", HttpStatusCode.BadRequest, "VALIDATION_ERROR"),
            ("""{"question":"birds","question":"other"}""", "application/json", HttpStatusCode.BadRequest, "VALIDATION_ERROR"),
            ("""{"question":"birds","userId":"someone-else"}""", "application/json", HttpStatusCode.BadRequest, "VALIDATION_ERROR"),
            ("""{"question":"\ud800"}""", "application/json", HttpStatusCode.BadRequest, "VALIDATION_ERROR"),
            ("""{"question":" "}""", "application/json", HttpStatusCode.BadRequest, "VALIDATION_ERROR"),
            ("""{"question":"آزمون خواندن چیست؟"}""", "application/json", HttpStatusCode.BadRequest, "UNSUPPORTED_LANGUAGE"),
            (new string(' ', 8193), "application/json", HttpStatusCode.RequestEntityTooLarge, "VALIDATION_ERROR"),
        })
        {
            using var request = ContentTestData.Send(HttpMethod.Post, Route, learner);
            request.Content = new StringContent(body);
            request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(media);
            using var response = await client.SendAsync(request, Ct);
            await ProblemAsync(response, status, code);
        }
        using var streamed = ContentTestData.Send(HttpMethod.Post, Route, learner);
        streamed.Content = new StreamContent(new NonSeekableBody(new byte[8193]));
        streamed.Content.Headers.ContentType = new("application/json");
        Assert.Null(streamed.Content.Headers.ContentLength);
        using var tooLarge = await client.SendAsync(streamed, Ct);
        await ProblemAsync(tooLarge, HttpStatusCode.RequestEntityTooLarge, "VALIDATION_ERROR");
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task AccountQuotaIsIndependentAndUnavailableSearchNeverCallsProvider()
    {
        var model = new Model((_, _) => throw new InvalidOperationException("Unexpected provider call."));
        await using var factory = Factory(model, extra: new() { ["AI:Assistant:RequestsPerMinute"] = "1" });
        using var client = ContentTestData.CreateClient(factory);
        var first = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-quota-a");
        var second = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-quota-b");
        using var unavailable = await AskAsync(client, first);
        await ProblemAsync(unavailable, HttpStatusCode.ServiceUnavailable, "ASSISTANT_RETRIEVAL_UNAVAILABLE");
        using var limited = await AskAsync(client, first);
        await ProblemAsync(limited, HttpStatusCode.TooManyRequests, "ASSISTANT_RATE_LIMITED");
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using var independent = await AskAsync(client, second);
        await ProblemAsync(independent, HttpStatusCode.ServiceUnavailable, "ASSISTANT_RETRIEVAL_UNAVAILABLE");
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task ReadsOnlyAuthenticatedLearnerAggregatesWithUtcBoundariesAndNoAttemptFinalization()
    {
        var model = new Model((request, _) => Task.FromResult(QuotedAnswer(request)));
        var logs = new TestLogSink();
        await using var factory = await SearchFactoryAsync(model,
            configure: services => services.AddSingleton<TimeProvider>(new TestClock()), logSink: logs);
        using var client = ContentTestData.CreateClient(factory);
        var first = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-profile-a");
        var second = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-profile-b");
        await IndexPassageAsync(factory.Services, first.Id);
        using (var noHistory = await AskAsync(client, second))
        {
            await AnswerAsync(noHistory);
        }
        Assert.Empty(Metrics(model.Inputs[0]));

        // Use the host clock to seed the boundary and keep auth/session time aligned with the test host.
        var now = factory.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        var boundary = new DateTimeOffset(now.UtcDateTime.Date.AddDays(-29), TimeSpan.Zero);
        var large = PassageWithQuestions(first.Id, 5, now);
        var small = PassageWithQuestions(first.Id, 2, now);
        var perfect = PassageWithQuestions(first.Id, 3, now);
        var overdue = Attempt.Start(first.Id, large.Id, now.AddHours(-2), TimeSpan.FromMinutes(10));
        var latestWrong = Score(first.Id, small, now.AddMinutes(-1), 1, RawAnswer);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
        db.AddRange(large, small, perfect);
        db.AddRange(Score(first.Id, large, boundary, 2), Score(first.Id, large, boundary.AddSeconds(-1), 5),
            latestWrong, overdue, Score(second.Id, small, now.AddMinutes(-1), 1));
        await db.SaveChangesAsync(Ct);

        using (var personalized = await AskAsync(client, first))
        {
            await AnswerAsync(personalized);
        }
        var firstRow = Assert.Single(Metrics(model.Inputs[1]));
        Assert.Equal("TrueFalseNotGiven", firstRow.GetProperty("questionType").GetString());
        Assert.Equal(42.9m, firstRow.GetProperty("accuracyPercent").GetDecimal());
        Assert.Equal("InvalidTfngAnswer", Assert.Single(firstRow.GetProperty("errorPatterns").EnumerateArray())
            .GetProperty("pattern").GetString());
        foreach (var secret in new[] { first.Id.ToString(), second.Id.ToString(), first.Email, second.Email,
                     latestWrong.Id.ToString(), RawAnswer, large.Title })
        {
            Assert.DoesNotContain(secret, model.Inputs[1].InputJson, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(AttemptStatus.InProgress,
            await db.Attempts.Where(attempt => attempt.Id == overdue.Id).Select(attempt => attempt.Status).SingleAsync(Ct));

        using (var sparse = await AskAsync(client, second))
        {
            await AnswerAsync(sparse);
        }
        Assert.Empty(Metrics(model.Inputs[2]));

        db.Add(Score(second.Id, perfect, now, 3));
        await db.SaveChangesAsync(Ct);
        using (var latestPerfect = await AskAsync(client, second))
        {
            await AnswerAsync(latestPerfect);
        }
        var secondRow = Assert.Single(Metrics(model.Inputs[3]));
        Assert.Equal(80m, secondRow.GetProperty("accuracyPercent").GetDecimal());
        Assert.Empty(secondRow.GetProperty("errorPatterns").EnumerateArray());
        Assert.NotNull(await logs.WaitForAsync(evt => evt.Properties.TryGetValue("TotalTokens", out var total) &&
            total.ToString() == "123"));
    }

    [Fact]
    public async Task LessonExampleCitationResolvesThroughTheLearnerLessonEndpoint()
    {
        const string Evidence = "The birds build nests in spring.";
        const string Paraphrase = "Spring is when birds construct nests.";
        const string ExampleText = Evidence + "\n" + Paraphrase;
        var model = new Model((request, _) => Task.FromResult(QuotedAnswer(request, ExampleText)));
        await using var factory = await SearchFactoryAsync(model);
        using var client = ContentTestData.CreateClient(factory);
        var learner = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-example");
        var lesson = Lesson.CreateDraft("Bird nest paraphrases", "Compare the original and equivalent sentences.",
            QuestionType.TrueFalseNotGiven, 0);
        var example = lesson.AddExample(Evidence, Paraphrase, 1);
        lesson.Publish();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            db.Lessons.Add(lesson);
            await db.SaveChangesAsync(Ct);
        }
        await IndexSourceAsync(factory.Services, new(SearchSourceKind.Lesson, lesson.Id));

        using var answer = await AskAsync(client, learner);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var result = await answer.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: Ct);
        Assert.Equal("answered", result.GetProperty("status").GetString());
        var citation = Assert.Single(result.GetProperty("citations").EnumerateArray());
        Assert.Equal("lesson", citation.GetProperty("sourceKind").GetString());
        Assert.Equal("example", citation.GetProperty("field").GetString());
        Assert.Equal(example.Id, citation.GetProperty("exampleId").GetGuid());

        using var source = ContentTestData.Get($"/api/lessons/{citation.GetProperty("sourceId").GetGuid()}", learner);
        using var response = await client.SendAsync(source, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: Ct);
        var resolved = Assert.Single(body.GetProperty("examples").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == citation.GetProperty("exampleId").GetGuid());
        Assert.Equal(Evidence, resolved.GetProperty("evidenceSentence").GetString());
        Assert.Equal(Paraphrase, resolved.GetProperty("paraphrase").GetString());
        Assert.Equal(1, resolved.GetProperty("sortOrder").GetInt32());
        string canonical = resolved.GetProperty("evidenceSentence").GetString() + "\n" + resolved.GetProperty("paraphrase").GetString();
        Assert.Equal(citation.GetProperty("excerpt").GetString(),
            canonical.Substring(citation.GetProperty("start").GetInt32(), citation.GetProperty("length").GetInt32()));
        Assert.Equal(1, model.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingBodyHoldsThePermitUntilCancellationOrTimeout(bool callerCancels)
    {
        var model = new Model((_, _) => throw new InvalidOperationException("Unexpected provider call."));
        await using var factory = Factory(model, extra: new()
        {
            ["AI:Assistant:MaxConcurrentRequests"] = "1",
            ["AI:Assistant:RequestTimeout"] = callerCancels ? "00:00:25" : "00:00:05",
        });
        using var client = ContentTestData.CreateClient(factory);
        var first = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-body-a");
        var second = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-body-b");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var body = new PendingBody();
        var pending = factory.Server.SendAsync(context =>
        {
            context.Request.Method = "POST";
            context.Request.Path = Route;
            context.Request.ContentType = "application/json";
            context.Request.Body = body;
            context.Request.Headers.Cookie = first.AccessCookie;
            context.Request.Headers["X-Requested-With"] = "bandup";
        }, cancel.Token);

        await body.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        using var busy = await AskAsync(client, second);
        await ProblemAsync(busy, HttpStatusCode.ServiceUnavailable, "ASSISTANT_BUSY");
        if (callerCancels)
        {
            await cancel.CancelAsync();
            var aborted = await pending.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal(StatusCodes.Status499ClientClosedRequest, aborted.Response.StatusCode);
        }
        else
        {
            var timedOut = await pending.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal((int)HttpStatusCode.ServiceUnavailable, timedOut.Response.StatusCode);
        }
        await body.Stopped.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        // TestHost may report client cancellation before server-side disposal finishes.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            using var invalid = ContentTestData.Send(HttpMethod.Post, Route, second, new { });
            using var response = await client.SendAsync(invalid, Ct);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                await ProblemAsync(response, HttpStatusCode.BadRequest, "VALIDATION_ERROR");
                using var next = await AskAsync(client, second);
                await ProblemAsync(next, HttpStatusCode.ServiceUnavailable, "ASSISTANT_RETRIEVAL_UNAVAILABLE");
                Assert.Equal(0, model.Calls);
                return;
            }
            await ProblemAsync(response, HttpStatusCode.ServiceUnavailable, "ASSISTANT_BUSY");
            await Task.Delay(25, Ct);
        }
        Assert.Fail("The process-wide permit was not released after the body read ended.");
    }

    [Fact]
    public async Task ProcessConcurrencyRejectsWithoutWaitingAndCancellationReleasesThePermit()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new Model(async (request, ct) =>
        {
            if (started.TrySetResult())
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                finally
                {
                    ended.TrySetResult();
                }
            }
            return QuotedAnswer(request);
        });
        await using var factory = await SearchFactoryAsync(model, new() { ["AI:Assistant:MaxConcurrentRequests"] = "1" });
        using var client = ContentTestData.CreateClient(factory);
        var first = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-concurrent-a");
        var second = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-concurrent-b");
        await IndexPassageAsync(factory.Services, first.Id);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var pending = AskAsync(client, first, cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
        using var busy = await AskAsync(client, second);
        await ProblemAsync(busy, HttpStatusCode.ServiceUnavailable, "ASSISTANT_BUSY");
        Assert.Equal(1, model.Calls);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        // TestHost may cancel the client task before the server-side finally releases the lease.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            using var response = await AskAsync(client, second);
            if (response.IsSuccessStatusCode)
            {
                await AnswerAsync(response);
                Assert.Equal(2, model.Calls);
                return;
            }
            await ProblemAsync(response, HttpStatusCode.ServiceUnavailable, "ASSISTANT_BUSY");
            await Task.Delay(25, Ct);
        }
        Assert.Fail("The process-wide permit was not released after cancellation.");
    }

    [Theory]
    [InlineData("archive", HttpStatusCode.ServiceUnavailable, "ASSISTANT_EVIDENCE_CHANGED")]
    [InlineData("deactivate", HttpStatusCode.Unauthorized, "UNAUTHORIZED")]
    [InlineData("timeout", HttpStatusCode.ServiceUnavailable, "ASSISTANT_TIMEOUT")]
    [InlineData("provider", HttpStatusCode.ServiceUnavailable, "ASSISTANT_PROVIDER_UNAVAILABLE")]
    [InlineData("invalid", HttpStatusCode.ServiceUnavailable, "ASSISTANT_INVALID_RESPONSE")]
    [InlineData("abstain", HttpStatusCode.OK, null)]
    public async Task KeepsEvidenceRacesAndProviderFailuresDistinctFromAbstention(
        string scenario, HttpStatusCode status, string? code)
    {
        BandUpApiFactory? activeFactory = null;
        ContentTestData.TestUser? activeLearner = null;
        Guid passageId = Guid.Empty;
        var model = new Model(async (request, ct) =>
        {
            if (scenario == "timeout")
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            if (scenario == "provider")
            {
                return LanguageModelResult.Failed(LanguageModelFailure.RateLimited);
            }
            if (scenario == "invalid")
            {
                return LanguageModelResult.Success("{");
            }
            if (scenario == "abstain")
            {
                return LanguageModelResult.Success("""{"status":"noAnswer","segments":[]}""");
            }
            await using var scope = activeFactory!.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BandUpDbContext>();
            if (scenario == "archive")
            {
                (await db.Passages.SingleAsync(item => item.Id == passageId, ct)).Archive();
            }
            else
            {
                (await db.Users.SingleAsync(item => item.Id == activeLearner!.Id, ct)).Deactivate();
            }
            await db.SaveChangesAsync(ct);
            return QuotedAnswer(request);
        });
        await using var factory = await SearchFactoryAsync(model, new()
        {
            ["AI:Assistant:RequestTimeout"] = scenario == "timeout" ? "00:00:04" : "00:00:25",
        });
        activeFactory = factory;
        using var client = ContentTestData.CreateClient(factory);
        var learner = await ContentTestData.RegisterAndLoginAsync(factory, client, "assistant-runtime");
        activeLearner = learner;
        passageId = await IndexPassageAsync(factory.Services, learner.Id);
        using var response = await AskAsync(client, learner);
        if (code is null)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: Ct);
            Assert.Equal("noAnswer", result.GetProperty("status").GetString());
            Assert.Equal("I don't have an answer.", result.GetProperty("answer").GetString());
            Assert.Empty(result.GetProperty("citations").EnumerateArray());
        }
        else
        {
            await ProblemAsync(response, status, code);
        }
        Assert.Equal(1, model.Calls);
        if (scenario == "deactivate")
        {
            using var inactive = await AskAsync(client, learner);
            await ProblemAsync(inactive, HttpStatusCode.Unauthorized, "UNAUTHORIZED");
            Assert.Equal(1, model.Calls);
        }
    }

    private BandUpApiFactory Factory(Model model, bool enabled = true, Dictionary<string, string?>? extra = null,
        Action<IServiceCollection>? configure = null, TestLogSink? logSink = null)
    {
        Dictionary<string, string?> settings = new()
        {
            ["AI:Assistant:Enabled"] = enabled.ToString(),
            ["AI:Assistant:AvalAI:ApiKey"] = "synthetic-assistant-key",
            ["AI:Assistant:RequestsPerMinute"] = "30",
        };
        foreach (var pair in extra ?? [])
        {
            settings[pair.Key] = pair.Value;
        }
        return new BandUpApiFactory(environment, overrides: settings, logSink: logSink, configureServices: services =>
        {
            services.AddKeyedSingleton<ILanguageModelClient>(AssistantModelResponse.ClientKey, model);
            configure?.Invoke(services);
        });
    }

    private async Task<BandUpApiFactory> SearchFactoryAsync(Model model, Dictionary<string, string?>? extra = null,
        Action<IServiceCollection>? configure = null, TestLogSink? logSink = null)
    {
        var settings = extra ?? [];
        settings["ConnectionStrings:Default"] = await environment.CreateIsolatedMigratedDatabaseAsync(Ct);
        settings["AI:Retrieval:Search:Enabled"] = "true";
        settings["AI:Retrieval:Embedding:Enabled"] = "true";
        settings["AI:Retrieval:Embedding:ArtifactPath"] = "test-encoder";
        return Factory(model, extra: settings, logSink: logSink, configure: services =>
        {
            services.AddSingleton<ISearchChunker>(SearchPersistenceTests.Chunker);
            services.AddScoped<ISearchQueryEncoder, Encoder>();
            services.AddSingleton<IEmbeddingModel, Encoder>();
            configure?.Invoke(services);
        });
    }

    private static async Task<Guid> IndexPassageAsync(IServiceProvider services, Guid author)
    {
        var seeded = await ContentTestData.SeedPublishedPassageAsync(services, author, "Bird nest evidence");
        await IndexSourceAsync(services, new(SearchSourceKind.ReadingPassage, seeded.PassageId));
        return seeded.PassageId;
    }

    private static async Task IndexSourceAsync(IServiceProvider services, SearchSourceKey key)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var active = Assert.IsType<ActiveSearchVersion>(
            await sp.GetRequiredService<ISearchProcessingAuthority>().TryActivateAsync(null, Ct));
        var source = Assert.IsType<SearchSourceSnapshot>(await sp.GetRequiredService<ISearchSourceReader>()
            .ReadAsync(key, Ct));
        var chunks = SearchPersistenceTests.Chunker.Chunk(source, Ct).Select(chunk => new EmbeddedSearchChunk(chunk, Vector())).ToArray();
        Assert.Equal(SearchReplacementResult.Replaced, await sp.GetRequiredService<ISearchIndexStore>()
            .ReplaceAsync(source, active, chunks, Ct));
    }

    private static Passage PassageWithQuestions(Guid author, int count, DateTimeOffset now)
    {
        var passage = Passage.CreateDraft($"Private-history-passage-{Guid.NewGuid():N}", "Birds build nests in spring.",
            "Source", "Usage", author);
        for (int index = 0; index < count; index++)
        {
            var question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, $"Private prompt {index}", index + 1);
            question.SetAnswerKey("True");
            question.SetExplanation("Private explanation", Quote);
            question.VerifyAnswerKey(author, now.AddYears(-1));
        }
        passage.Publish(now.AddYears(-1));
        return passage;
    }

    private static Attempt Score(Guid owner, Passage passage, DateTimeOffset at, int correct, string? wrong = null)
    {
        var attempt = Attempt.Start(owner, passage.Id, at.AddMinutes(-1), TimeSpan.FromMinutes(10));
        ScoringKey[] keys = [.. passage.Questions.Select(question => new ScoringKey(question.Id, question.Type, "True", []))];
        List<SubmittedAnswer> answers = [.. keys.Take(correct).Select(key => new SubmittedAnswer(key.QuestionId, "True"))];
        if (wrong is not null)
        {
            answers.Add(new(keys[correct].QuestionId, wrong));
        }
        attempt.Submit(answers, keys, Guid.NewGuid().ToString(), at);
        return attempt;
    }

    private static LanguageModelResult QuotedAnswer(LanguageModelRequest request, string quote = Quote)
    {
        using var payload = JsonDocument.Parse(request.InputJson);
        var evidence = Assert.Single(payload.RootElement.GetProperty("evidence").EnumerateArray(),
            item => item.GetProperty("text").GetString() == quote);
        string? id = evidence.GetProperty("id").GetString();
        return LanguageModelResult.Success(JsonSerializer.Serialize(new
        {
            status = "answered",
            segments = new[] { id },
        }), totalTokens: 123);
    }

    private static JsonElement.ArrayEnumerator Metrics(LanguageModelRequest request) =>
        JsonSerializer.Deserialize<JsonElement>(request.InputJson).GetProperty("learnerContext").EnumerateArray();

    private static async Task<HttpResponseMessage> AskAsync(HttpClient client, ContentTestData.TestUser user,
        CancellationToken? cancellationToken = null)
    {
        using var request = ContentTestData.Send(HttpMethod.Post, Route, user, new { question = Question });
        return await client.SendAsync(request, cancellationToken ?? Ct);
    }

    private static async Task AnswerAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: Ct);
        Assert.Equal("answered", body.GetProperty("status").GetString());
        Assert.Equal(Quote, body.GetProperty("answer").GetString());
        Assert.Equal(Quote, Assert.Single(body.GetProperty("citations").EnumerateArray()).GetProperty("excerpt").GetString());
    }

    private static async Task ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: Ct);
        Assert.Equal(code, body.GetProperty("code").GetString());
    }

    private static float[] Vector()
    {
        var vector = new float[384];
        vector[0] = 1;
        return vector;
    }

    private sealed class Model(Func<LanguageModelRequest, CancellationToken, Task<LanguageModelResult>> generate)
        : ILanguageModelClient
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<LanguageModelRequest> inputs = new();
        public LanguageModelRequest[] Inputs => inputs.ToArray();
        public int Calls => inputs.Count;

        public Task<LanguageModelResult> GenerateAsync(LanguageModelRequest request, TimeSpan budget, CancellationToken ct)
        {
            inputs.Enqueue(request);
            return generate(request, ct);
        }
    }

    private sealed class Encoder : ISearchQueryEncoder, IEmbeddingModel
    {
        public SearchIndexVersion Version => SearchPersistenceTests.Chunker.Version;
        public int Dimensions => 384;
        public void Validate(string query, int maxTokens, CancellationToken ct) { }
        public Task<float[]> EmbedAsync(string query, CancellationToken ct) => Task.FromResult(Vector());
        public Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct) =>
            Task.FromResult(texts.Select(_ => Vector()).ToArray());
    }

    private sealed class NonSeekableBody(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class PendingBody : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
            finally
            {
                Stopped.TrySetResult();
            }
        }
    }
}
