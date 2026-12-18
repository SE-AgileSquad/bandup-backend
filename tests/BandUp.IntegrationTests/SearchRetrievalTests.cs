using BandUp.Application.Abstractions;
using BandUp.Application.Features.Search;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Infrastructure.AI.Retrieval;
using BandUp.Infrastructure.Persistence;
using BandUp.Infrastructure.Persistence.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace BandUp.IntegrationTests;

public sealed class SearchRetrievalTests(SearchPostgres postgres) : IClassFixture<SearchPostgres>
{
    private static readonly ISearchChunker Chunker = SearchPersistenceTests.Chunker;
    public static bool ModelsAvailable => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BANDUP_ONNX_TEST_MODELS"));

    [Fact]
    public async Task BothChannelsExcludeStandaloneTitlesBeforeCandidateLimits()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = postgres.CreateContext();
        var caller = await AddCallerAsync(db, ct);
        var target = await AddLessonAsync(db, "Lanternfish migration lanternfish migration lanternfish migration",
            "Researchers recorded lanternfish migration near the coast.", ct);
        var distractor = await AddLessonAsync(db, "Lanternfish migration lanternfish migration",
            "The field team recorded observations on Tuesday.", ct);
        var active = await postgres.ActiveAsync();
        foreach (var lesson in new[] { target, distractor })
        {
            await IndexAsync(db, lesson, active, chunk =>
            {
                if (chunk.Citation.Field == SearchCitationField.Title)
                {
                    return Unit(101);
                }

                var vector = Unit(102);
                if (chunk.Source.Id == target.Id && chunk.Citation.Field == SearchCitationField.Body)
                {
                    vector[101] = 0.8f;
                    vector[102] = 0.6f;
                }

                return vector;
            }, ct);
        }

        var options = new SearchRetrievalOptions { SemanticDepth = 1, LexicalDepth = 1, OverfetchFactor = 1 };
        var hits = await Store(db).FindAsync(caller.Id, active, "lanternfish migration", Unit(101), options, ct);

        Assert.Equal(SearchRetrievalStatus.Completed, hits.Status);
        Assert.Equal(1, hits.SemanticFetched);
        Assert.Equal(1, hits.LexicalFetched);
        foreach (var hit in new[] { Assert.Single(hits.Semantic), Assert.Single(hits.Lexical) })
        {
            Assert.Equal(target.Id, hit.Candidate.Chunk.Source.Id);
            Assert.Equal(SearchCitationField.Body, hit.Candidate.Chunk.Citation.Field);
            Assert.Equal(target.Body, hit.Candidate.Chunk.Text);
        }
    }

    [Fact]
    public async Task PgvectorAndEnglishSearchRankIndependentlyAndRefillPastStaleChunks()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = postgres.CreateContext();
        var caller = await AddCallerAsync(db, ct);
        var semantic = await AddLessonAsync(db, "Celestial semantic rank", "Seven distant planets orbit the star.", ct);
        var lexical = await AddLessonAsync(db, "Lexical test", "Citrus groves. Citrus fruit thrives.", ct);
        var weaker = await AddLessonAsync(db, "Other lexical test", "Citrus grows here.", ct);
        var stale = await AddLessonAsync(db, "Stale test", "Citrus citrus citrus citrus.", ct);
        var archived = await AddLessonAsync(db, "Archived test", "Citrus archived.", ct);
        var deleted = await AddLessonAsync(db, "Deleted test", "Citrus deleted.", ct);
        var incompatible = await AddLessonAsync(db, "Incompatible test", "Citrus incompatible.", ct);
        var draft = await AddLessonAsync(db, "Draft test", "Citrus draft.", ct);
        var active = await postgres.ActiveAsync();
        foreach (var lesson in new[] { semantic, lexical, weaker, stale, archived, deleted, incompatible, draft })
        {
            await IndexAsync(db, lesson, active, chunk =>
                chunk.Source.Id == semantic.Id && chunk.Citation.Field == SearchCitationField.Body ? Unit(8) :
                chunk.Source.Id == stale.Id && chunk.Citation.Field == SearchCitationField.Body ? Unit(8) : Unit(7), ct);
        }

        stale.Edit(stale.Title, "Changed while still published.", 0);
        archived.Archive();
        db.Remove(deleted);
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlAsync($"UPDATE search.indexed_sources SET encoder_version = 'different-version' WHERE source_id = {incompatible.Id}", ct);
        // Keep a compatible index behind to exercise publication filtering even when a draft has index rows.
        await db.Database.ExecuteSqlAsync($"UPDATE learning.lessons SET status = 'Draft' WHERE id = {draft.Id}", ct);
        var store = Store(db);
        var options = new SearchRetrievalOptions { Enabled = true, SemanticDepth = 1, LexicalDepth = 2 };
        var hits = await store.FindAsync(caller.Id, active, "citrus!!!", Unit(8), options, ct);

        var nearest = Assert.Single(hits.Semantic);
        Assert.Equal(0d, nearest.Score, 6);
        Assert.Equal(semantic.Id, nearest.Candidate.Chunk.Source.Id);
        Assert.Equal(new[] { lexical.Id, weaker.Id }, hits.Lexical.Select(hit => hit.Candidate.Chunk.Source.Id));
        Assert.True(hits.Lexical[0].Score > hits.Lexical[1].Score);
        Assert.True(hits.Rejected >= 1);
        var all = await store.FindAsync(caller.Id, active, "citrus", Unit(8), new(), ct);
        Assert.DoesNotContain(all.Semantic.Concat(all.Lexical), hit =>
            new[] { draft.Id, archived.Id, deleted.Id, stale.Id, incompatible.Id }.Contains(hit.Candidate.Chunk.Source.Id));
        Assert.Empty((await store.FindAsync(caller.Id, active, "the and of", Unit(8), options, ct)).Lexical);
        Assert.Empty((await store.FindAsync(caller.Id, active, "'; SELECT 1; --", Unit(8), options, ct)).Lexical);

        var authorization = await store.FindAsync(Guid.NewGuid(), active, "citrus", Unit(8), options, ct);
        Assert.Equal(SearchRetrievalStatus.Unauthorized, authorization.Status);
        Assert.Empty(authorization.Semantic);
        Assert.Empty(authorization.Lexical);
    }

    [Theory]
    [InlineData("embedding edit")]
    [InlineData("reranking replace")]
    [InlineData("reranking archive")]
    [InlineData("reranking delete")]
    [InlineData("reranking activation")]
    [InlineData("reranking deactivate caller")]
    public async Task MutationsDuringInferenceCannotExposeAnOldCandidate(string mutation)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var writer = postgres.CreateContext();
        var caller = await AddCallerAsync(writer, ct);
        var lesson = await AddLessonAsync(writer, "Quokka food", "Quokkas eat leaves.", ct);
        var active = await postgres.ActiveAsync();
        await IndexAsync(writer, lesson, active, _ => Unit(12), ct);

        await using var provider = Provider(caller.Id, reranking: true, services =>
        {
            services.Configure<RerankingOptions>(options => options.BatchSize = 12);
            services.AddScoped<ISearchQueryEncoder>(sp => new ProbeEncoder(sp.GetRequiredService<BandUpDbContext>(),
                mutation == "embedding edit" ? ChangeAsync : null));
            services.AddScoped<IReranker>(sp => new ProbeReranker(sp.GetRequiredService<BandUpDbContext>(), async (pairs, token) =>
            {
                if (mutation == "embedding edit")
                {
                    Assert.DoesNotContain(pairs, pair => pair.Document.Contains("Quokkas eat leaves.", StringComparison.Ordinal));
                }
                else
                {
                    Assert.Contains(pairs, pair => pair.Document == "Quokkas eat leaves.");
                    await ChangeAsync(token);
                }
                return new(RerankingStatus.Scored, pairs.Select((_, i) => (float)i).ToArray());
            }));
        });

        await using var scope = provider.CreateAsyncScope();
        var search = scope.ServiceProvider.GetRequiredService<ISearchRetrieval>();
        try
        {
            var response = await search.RetrieveAsync("quokkas eat leaves", 10, ct);
            Assert.DoesNotContain(response.Hits, hit => hit.Candidate.Chunk.Source.Id == lesson.Id);
            Assert.Equal(mutation switch
            {
                "reranking activation" => SearchRetrievalStatus.VersionUnavailable,
                "reranking deactivate caller" => SearchRetrievalStatus.Unauthorized,
                _ => SearchRetrievalStatus.Completed
            }, response.Status);
        }
        finally
        {
            // Keep the shared fixture's other tests independent of the inserted index and lesson.
            await writer.Database.ExecuteSqlAsync($"DELETE FROM search.indexed_sources WHERE source_id = {lesson.Id}", ct);
            await writer.Lessons.Where(item => item.Id == lesson.Id).ExecuteDeleteAsync(ct);
        }

        async Task ChangeAsync(CancellationToken token)
        {
            switch (mutation)
            {
                case "embedding edit":
                case "reranking replace":
                    lesson.Edit(lesson.Title, "A new canonical revision of the lesson.", 0);
                    break;
                case "reranking archive":
                    lesson.Archive();
                    break;
                case "reranking delete":
                    writer.Remove(lesson);
                    break;
                case "reranking activation":
                    // Re-activating the same processing identity still changes its generation.
                    Assert.NotNull(await new EfSearchProcessingAuthority(writer, Chunker).TryActivateAsync(active.Generation, token));
                    return;
                case "reranking deactivate caller":
                    caller.Deactivate();
                    break;
            }
            await writer.SaveChangesAsync(token);
            if (mutation == "reranking replace")
            {
                await IndexAsync(writer, lesson, active, _ => Unit(12), token);
            }
        }
    }

    [Fact]
    public async Task CandidateAndPublicationUseTheSameRepeatableReadSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var writer = postgres.CreateContext();
        var caller = await AddCallerAsync(writer, ct);
        var lesson = await AddLessonAsync(writer, "Coherent snapshot", "Walruses swim in Arctic waters.", ct);
        var active = await postgres.ActiveAsync();
        await IndexAsync(writer, lesson, active, _ => Unit(21), ct);
        await using var reader = postgres.CreateContext();

        var gatedProjection = new ProjectionHook(new EfSearchSourceReader(reader), async token =>
        {
            lesson.Edit(lesson.Title, "The publication has changed.", 0);
            await writer.SaveChangesAsync(token);
            await IndexAsync(writer, lesson, active, _ => Unit(21), token);
        }, lesson.Id);
        var store = new EfSearchCandidateStore(reader, new EfSearchProcessingAuthority(reader, Chunker), gatedProjection);
        var captured = await store.FindAsync(caller.Id, active, "walruses", Unit(21), new(), ct);
        var old = Assert.Single(captured.Lexical, hit => hit.Candidate.Chunk.Source.Id == lesson.Id).Candidate;
        Assert.Equal("Walruses swim in Arctic waters.", old.Chunk.Text);
        var current = await store.FindAsync(caller.Id, active, "publication", Unit(21), new(), ct);
        var replacement = Assert.Single(current.Lexical, hit =>
            hit.Candidate.Chunk.Source.Id == lesson.Id && hit.Candidate.Chunk.Citation.Field == SearchCitationField.Body).Candidate;
        Assert.NotEqual(old.ChunkId, replacement.ChunkId);

        var final = await store.ValidateAsync(caller.Id, active, [old, replacement], ct);
        Assert.Equal(replacement.ChunkId, Assert.Single(final.Eligible));

        await writer.Database.ExecuteSqlAsync($"UPDATE search.search_chunks SET citation_start = citation_start + 1 WHERE id = {replacement.ChunkId}", ct);
        Assert.Empty((await store.ValidateAsync(caller.Id, active, [replacement], ct)).Eligible);
        Assert.DoesNotContain((await store.FindAsync(caller.Id, active, "publication", Unit(21), new(), ct)).Lexical,
            hit => hit.Candidate.ChunkId == replacement.ChunkId);
    }

    [Fact]
    public async Task ReadingReturnsOnlyThePublishedRevisionAndRejectsAnInjectedAnswer()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = postgres.CreateContext();
        var caller = await AddCallerAsync(db, ct);
        var passage = Passage.CreateDraft("Migrating birds", "Swallows cross the ocean.", "Source note", "Usage basis", caller.Id);
        var question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "Hidden question", 1);
        question.SetAnswerKey("True");
        question.SetExplanation("Confidential grading explanation", evidenceSentence: "Swallows cross the ocean.");
        question.VerifyAnswerKey(caller.Id, DateTimeOffset.UtcNow);
        passage.Publish(DateTimeOffset.UtcNow);
        db.Add(passage);
        await db.SaveChangesAsync(ct);
        var key = new SearchSourceKey(SearchSourceKind.ReadingPassage, passage.Id);
        var snapshot = Assert.IsType<SearchSourceSnapshot>(await new EfSearchSourceReader(db).ReadAsync(key, ct));
        var active = await postgres.ActiveAsync();
        Assert.Equal(SearchReplacementResult.Replaced, await postgres.CreateStore().ReplaceAsync(snapshot, active,
            Chunker.Chunk(snapshot, ct).Select(chunk => new EmbeddedSearchChunk(chunk, Unit(22))).ToArray(), ct));

        var store = Store(db);
        var hits = await store.FindAsync(caller.Id, active, "swallows", Unit(22), new(), ct);
        var visible = Assert.Single(hits.Lexical, hit => hit.Candidate.Chunk.Source == key).Candidate;
        Assert.Equal(passage.Version, visible.SourceRevision);
        Assert.Equal(passage.Body, visible.Chunk.Text);
        Assert.DoesNotContain(hits.Semantic, hit => hit.Candidate.Chunk.Text.Contains("grading", StringComparison.Ordinal));

        // Simulate an index row contaminated with protected content while retaining its owner fingerprint.
        await db.Database.ExecuteSqlAsync(
            $"UPDATE search.search_chunks SET text = 'Confidential grading explanation' WHERE id = {visible.ChunkId}", ct);
        var injected = await store.FindAsync(caller.Id, active, "confidential grading", Unit(22), new(), ct);
        Assert.DoesNotContain(injected.Lexical.Concat(injected.Semantic), hit => hit.Candidate.ChunkId == visible.ChunkId);
        Assert.Empty((await store.ValidateAsync(caller.Id, active, [visible], ct)).Eligible);
    }

    [Theory]
    [InlineData(RerankingStatus.Scored)]
    [InlineData(RerankingStatus.Busy)]
    [InlineData(RerankingStatus.TimedOut)]
    [InlineData(RerankingStatus.InputTooLong)]
    public async Task RerankingAccountsForRepeatedQueryAndAppliesEveryBatchOrNone(RerankingStatus outcome)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var callerDb = postgres.CreateContext();
        var caller = await AddCallerAsync(callerDb, ct);
        int batches = 0;
        CancellationToken firstBatchToken = default;
        await using var provider = Provider(caller.Id, reranking: true, services =>
        {
            services.PostConfigure<RerankingOptions>(options =>
            {
                options.BatchSize = 8;
                options.MaxTextCharacters = 5;
                options.MaxBatchCharacters = 9;
                options.TimeoutMilliseconds = outcome == RerankingStatus.TimedOut ? 250 : 10000;
            });
            services.AddScoped<IReranker>(sp => new ProbeReranker(sp.GetRequiredService<BandUpDbContext>(), async (pairs, token) =>
            {
                var pair = Assert.Single(pairs);
                batches++;
                if (batches == 1)
                {
                    firstBatchToken = token;
                }
                else
                {
                    Assert.Equal(firstBatchToken, token);
                }
                if (batches == 2 && outcome == RerankingStatus.TimedOut)
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                return batches == 2 && outcome != RerankingStatus.Scored
                    ? new(outcome, [])
                    : new(RerankingStatus.Scored, [pair.Document == "one" ? -2 : 3]);
            }));
        });
        await using var scope = provider.CreateAsyncScope();
        var model = scope.ServiceProvider.GetRequiredService<ISearchCandidateReranker>();
        var result = await model.ScoreAsync([new("query", "one"), new("query", "two")], ct);
        Assert.Equal(2, batches);
        Assert.Equal(outcome, result.Status);
        Assert.Equal(outcome == RerankingStatus.Scored ? new float[] { -2, 3 } : [], result.Scores);
    }

    [Fact(SkipUnless = nameof(ModelsAvailable), Skip = "Set BANDUP_ONNX_TEST_MODELS to opt in.")]
    public async Task RealMiniLmAndCrossEncoderRetrieveAndRerankUsingPostgreSql()
    {
        var ct = TestContext.Current.CancellationToken;
        var models = Environment.GetEnvironmentVariable("BANDUP_ONNX_TEST_MODELS")!;
        await using var db = postgres.CreateContext();
        var caller = await AddCallerAsync(db, ct);
        var destination = await AddLessonAsync(db, "Astronomical observations",
            "A telescope gathers light from distant stars in the night sky.", ct);
        var distractor = await AddLessonAsync(db, "Garden maintenance",
            "Prune the rose bushes after the last frost.", ct);
        var active = await postgres.ActiveAsync();

        await using var provider = Provider(caller.Id, reranking: true, services =>
        {
            services.AddSingleton<ISearchChunker, SearchChunker>();
            services.Configure<EmbeddingOptions>(options =>
            {
                options.Enabled = true;
                options.ArtifactPath = Path.Combine(models, "minilm");
            });
            services.Configure<RerankingOptions>(options =>
            {
                options.ArtifactPath = Path.Combine(models, "reranker");
                options.BatchSize = 1;
                options.TimeoutMilliseconds = 15000;
            });
        });
        await using var scope = provider.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var realChunker = sp.GetRequiredService<ISearchChunker>();
        foreach (var lesson in new[] { destination, distractor })
        {
            var source = Assert.IsType<SearchSourceSnapshot>(await new EfSearchSourceReader(db).ReadAsync(Key(lesson), ct));
            var chunks = realChunker.Chunk(source, ct);
            var vectors = await sp.GetRequiredService<IEmbeddingModel>().EmbedBatchAsync(chunks.Select(chunk => chunk.Text).ToArray(), ct);
            Assert.Equal(SearchReplacementResult.Replaced, await postgres.CreateStore(realChunker).ReplaceAsync(source, active,
                chunks.Select((chunk, i) => new EmbeddedSearchChunk(chunk, vectors[i])).ToArray(), ct));
        }

        const string query = "How do telescopes collect light from stars?";
        var search = sp.GetRequiredService<ISearchRetrieval>();
        var result = await search.RetrieveAsync(query, topK: 10, cancellationToken: ct);
        Assert.Equal(SearchRetrievalStatus.Completed, result.Status);
        Assert.Equal(RerankingStatus.Scored, result.Reranking);
        var target = Assert.Single(result.Hits, hit =>
            hit.Candidate.Chunk.Source.Id == destination.Id && hit.Candidate.Chunk.Citation.Field == SearchCitationField.Body);
        Assert.Equal(1, target.SemanticRank);
        Assert.Equal(target, result.Hits[0]);
        Assert.NotNull(target.RerankerLogit);

        var reranker = sp.GetRequiredService<IReranker>();
        foreach (var hit in result.Hits.Where(hit => hit.RerankerLogit.HasValue))
        {
            var row = hit.Candidate.Chunk;
            var expected = await reranker.ScoreAsync([new(query, row.Text)], ct);
            Assert.Equal(RerankingStatus.Scored, expected.Status);
            Assert.Equal(Assert.Single(expected.Scores), hit.RerankerLogit!.Value, 4);
        }
        var citation = target.Candidate.Chunk.Citation;
        Assert.Equal(target.Candidate.Chunk.Text, destination.Body.Substring(citation.Start, citation.Length));

        var overlength = await Assert.ThrowsAsync<InferenceInputLimitException>(() =>
            search.RetrieveAsync(string.Join(' ', Enumerable.Repeat("a", 219)), cancellationToken: ct));
        Assert.Equal(InferenceInputLimit.Tokens, overlength.Kind);
    }

    [Fact]
    public async Task DisabledRerankerDoesNotResolveModelAndUnauthorizedCallerDoesNotRunInference()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = postgres.CreateContext();
        var user = await AddCallerAsync(db, ct);
        await using var provider = Provider(user.Id, reranking: false, services =>
        {
            services.AddSingleton<IReranker>(_ => throw new InvalidOperationException("The disabled model was resolved."));
            services.AddScoped<ISearchQueryEncoder>(sp => new ProbeEncoder(sp.GetRequiredService<BandUpDbContext>()));
        });
        await using var scope = provider.CreateAsyncScope();
        var search = scope.ServiceProvider.GetRequiredService<ISearchRetrieval>();
        var result = await search.RetrieveAsync("telescope", cancellationToken: ct);
        Assert.Equal(RerankingStatus.Disabled, result.Reranking);

        user.Deactivate();
        await db.SaveChangesAsync(ct);
        var denied = await search.RetrieveAsync("telescope", cancellationToken: ct);
        Assert.Equal(SearchRetrievalStatus.Unauthorized, denied.Status);
        Assert.Empty(denied.Hits);
    }

    private ServiceProvider Provider(Guid caller, bool reranking, Action<IServiceCollection> configure)
    {
        var config = new ConfigurationManager();
        var user = Substitute.For<ICurrentUser>();
        user.UserId.Returns(caller);
        user.IsAuthenticated.Returns(true);
        var services = new ServiceCollection().AddLogging()
            .AddSingleton<IConfiguration>(config)
            .AddSingleton(TimeProvider.System)
            .AddSingleton(user)
            .AddScoped(_ => postgres.CreateContext())
            .AddScoped<ISearchProcessingAuthority, EfSearchProcessingAuthority>()
            .AddScoped<ISearchSourceReader, EfSearchSourceReader>()
            .AddSingleton(Chunker);
        services.AddLocalRetrievalInference();
        services.AddSearchRetrieval();
        services.Configure<SearchRetrievalOptions>(options => options.Enabled = true);
        services.Configure<RerankingOptions>(options =>
        {
            options.Enabled = reranking;
            options.ArtifactPath = "supplied by the test";
        });
        configure(services);
        return services.BuildServiceProvider();
    }

    private static EfSearchCandidateStore Store(BandUpDbContext db) =>
        new(db, new EfSearchProcessingAuthority(db, Chunker), new EfSearchSourceReader(db));

    private async Task IndexAsync(BandUpDbContext db, Lesson lesson, ActiveSearchVersion active,
        Func<SearchChunk, float[]> vector, CancellationToken ct)
    {
        var snapshot = Assert.IsType<SearchSourceSnapshot>(await new EfSearchSourceReader(db).ReadAsync(Key(lesson), ct));
        Assert.Equal(SearchReplacementResult.Replaced, await postgres.CreateStore().ReplaceAsync(snapshot, active,
            Chunker.Chunk(snapshot, ct).Select(chunk => new EmbeddedSearchChunk(chunk, vector(chunk))).ToArray(), ct));
    }

    private static SearchSourceKey Key(Lesson lesson) => new(SearchSourceKind.Lesson, lesson.Id);

    private static async Task<Lesson> AddLessonAsync(BandUpDbContext db, string title, string body, CancellationToken ct)
    {
        var lesson = Lesson.CreateDraft(title, body, QuestionType.TrueFalseNotGiven, 0);
        lesson.AddExample("Public evidence", "Public paraphrase", 1);
        lesson.Publish();
        db.Add(lesson);
        await db.SaveChangesAsync(ct);
        return lesson;
    }

    private static async Task<User> AddCallerAsync(BandUpDbContext db, CancellationToken ct)
    {
        var user = User.Create($"{Guid.NewGuid():N}@example.test", "Test learner", "hash", DateTimeOffset.UtcNow);
        db.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }

    private static float[] Unit(int dimension)
    {
        var vector = new float[384];
        vector[dimension] = 1;
        return vector;
    }

    private sealed class ProbeEncoder(BandUpDbContext db, Func<CancellationToken, Task>? before = null) : ISearchQueryEncoder
    {
        public SearchIndexVersion Version => Chunker.Version;
        public void Validate(string query, int maxTokens, CancellationToken ct) { }
        public async Task<float[]> EmbedAsync(string query, CancellationToken ct)
        {
            Assert.Null(db.Database.CurrentTransaction);
            Assert.Null(System.Transactions.Transaction.Current);
            if (before is not null)
            {
                await before(ct);
            }
            return Unit(12);
        }
    }

    private sealed class ProbeReranker(BandUpDbContext db,
        Func<IReadOnlyList<QueryDocumentPair>, CancellationToken, Task<RerankingResult>> score) : IReranker
    {
        public int CandidateCount => 12;
        public Task<RerankingResult> ScoreAsync(IReadOnlyList<QueryDocumentPair> pairs, CancellationToken cancellationToken)
        {
            Assert.Null(db.Database.CurrentTransaction);
            Assert.Null(System.Transactions.Transaction.Current);
            return score(pairs, cancellationToken);
        }
    }

    private sealed class ProjectionHook(ISearchSourceReader reader, Func<CancellationToken, Task> mutate, Guid target)
        : ISearchSourceReader
    {
        private bool fired;
        public async Task<SearchSourceSnapshot?> ReadAsync(SearchSourceKey source, CancellationToken cancellationToken = default)
        {
            if (source.Id == target && !fired)
            {
                fired = true;
                await mutate(cancellationToken);
            }
            return await reader.ReadAsync(source, cancellationToken);
        }
    }
}
