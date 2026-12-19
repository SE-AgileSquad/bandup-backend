using BandUp.Application.Features.Search;
using BandUp.Domain.Content;
using BandUp.Domain.Identity;
using BandUp.Domain.Learning;
using BandUp.Infrastructure.Persistence;
using BandUp.Infrastructure.Persistence.Search;
using BandUp.Worker.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BandUp.IntegrationTests;

public sealed class SearchReconciliationTests(SearchPostgres postgres) : IClassFixture<SearchPostgres>
{
    [Fact]
    public async Task FinitePassRecoversMissedPublicationAndFailedSourceWhileNewerKeysKeepArriving()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var db = postgres.CreateContext();
        var catalog = new EfSearchReconciliationCatalog(db);
        const SearchSourceKind kind = SearchSourceKind.Lesson;
        Assert.Null(await catalog.ReadUpperBoundAsync(kind, false, ct));

        var missed = AddLesson(db, 10, "Missed publication", published: false);
        var failed = AddLesson(db, 20, "Temporarily invalid");
        var tail = AddLesson(db, 30, "Original end of pass");
        await db.SaveChangesAsync(ct);

        var encoder = new RecoverableEncoder();
        var store = postgres.CreateStore();
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton(TimeProvider.System)
            .AddSingleton(Options.Create(new SearchIndexingOptions { PageSize = 1, SourcesPerCycle = 1 }))
            .AddSingleton<ISearchChunker>(SearchPersistenceTests.Chunker)
            .AddSingleton<ISearchIndexEncoder>(encoder)
            .AddSingleton(store)
            .AddScoped(_ => postgres.CreateContext())
            .AddScoped<ISearchProcessingAuthority, EfSearchProcessingAuthority>()
            .AddScoped<ISearchReconciliationCatalog, EfSearchReconciliationCatalog>()
            .AddScoped<ISearchSourceReader, EfSearchSourceReader>()
            .AddScoped<SearchIndexingWorkflow>()
            .AddSingleton<SearchIndexJobRunner>()
            .AddSingleton<SearchReconciliationService>()
            .BuildServiceProvider();
        var sweep = services.GetRequiredService<SearchReconciliationService>();

        Assert.Equal(tail.Id, await catalog.ReadUpperBoundAsync(kind, false, ct));
        await sweep.RunCycleAsync(ct);
        Assert.Equal(1, encoder.FailedCalls);
        Assert.Equal(SearchIndexState.Missing, await store.GetStateAsync(new(kind, failed.Id), ct));

        // Save directly so no broker signal can rescue the publication behind the cursor.
        missed.Publish();
        encoder.Recovered = true;
        var firstArrival = AddLesson(db, 40, "First concurrent arrival");
        await db.SaveChangesAsync(ct);
        Assert.Equal(firstArrival.Id, await catalog.ReadUpperBoundAsync(kind, false, ct));
        Assert.Equal(new[] { tail.Id }, await catalog.ReadPageAsync(kind, false, failed.Id, tail.Id, 1, ct));
        Assert.Empty(await catalog.ReadPageAsync(kind, false, tail.Id, tail.Id, 1, ct));

        await sweep.RunCycleAsync(ct);
        Assert.Equal(SearchIndexState.Current, await store.GetStateAsync(new(kind, tail.Id), ct));
        Assert.Equal(SearchIndexState.Missing, await store.GetStateAsync(new(kind, missed.Id), ct));
        Assert.Equal(tail.Id, await catalog.ReadUpperBoundAsync(kind, true, ct));

        // Each cycle gets a new higher key, so an open-ended publication pass would never wrap.
        for (int timestamp = 41; timestamp < 55; timestamp++)
        {
            AddLesson(db, timestamp, "Continued growth");
            await db.SaveChangesAsync(ct);
            await sweep.RunCycleAsync(ct);
        }

        Assert.Equal(SearchIndexState.Current, await store.GetStateAsync(new(kind, missed.Id), ct));
        Assert.Equal(SearchIndexState.Current, await store.GetStateAsync(new(kind, failed.Id), ct));
        Assert.NotEqual(tail.Id, await catalog.ReadUpperBoundAsync(kind, true, ct));
        Assert.Equal(new[] { missed.Id, failed.Id, tail.Id },
            await catalog.ReadPageAsync(kind, true, Guid.Empty, tail.Id, 128, ct));

        const SearchSourceKind reading = SearchSourceKind.ReadingPassage;
        Assert.Null(await catalog.ReadUpperBoundAsync(reading, false, ct));
        Assert.Null(await catalog.ReadUpperBoundAsync(reading, true, ct));
        var author = User.Create("search-catalog@example.test", "Test author", "hash", DateTimeOffset.UtcNow);
        db.Add(author);
        await using var scope = services.CreateAsyncScope();
        var workflow = scope.ServiceProvider.GetRequiredService<SearchIndexingWorkflow>();
        var firstPassage = AddPublishedPassage(db, author.Id, 60);
        await db.SaveChangesAsync(ct);
        Assert.Equal(SearchIndexingOutcome.Indexed, await workflow.ReconcileAsync(new(reading, firstPassage.Id), 2, ct));
        var publishedUpper = Assert.IsType<Guid>(await catalog.ReadUpperBoundAsync(reading, false, ct));
        var indexedUpper = Assert.IsType<Guid>(await catalog.ReadUpperBoundAsync(reading, true, ct));

        var laterPassage = AddPublishedPassage(db, author.Id, 61);
        await db.SaveChangesAsync(ct);
        Assert.Equal(SearchIndexingOutcome.Indexed, await workflow.ReconcileAsync(new(reading, laterPassage.Id), 2, ct));
        Assert.Equal(laterPassage.Id, await catalog.ReadUpperBoundAsync(reading, false, ct));
        Assert.Equal(laterPassage.Id, await catalog.ReadUpperBoundAsync(reading, true, ct));
        Assert.Equal(new[] { firstPassage.Id }, await catalog.ReadPageAsync(reading, false, Guid.Empty, publishedUpper, 1, ct));
        Assert.Equal(new[] { firstPassage.Id }, await catalog.ReadPageAsync(reading, true, Guid.Empty, indexedUpper, 1, ct));

        firstPassage.Archive();
        await db.SaveChangesAsync(ct);
        Assert.Empty(await catalog.ReadPageAsync(reading, false, Guid.Empty, publishedUpper, 1, ct));
        Assert.Equal(new[] { firstPassage.Id }, await catalog.ReadPageAsync(reading, true, Guid.Empty, indexedUpper, 1, ct));
    }

    private static Passage AddPublishedPassage(BandUpDbContext db, Guid authorId, int timestamp)
    {
        var passage = Passage.CreateDraft("Public passage", "Public passage body", "Source note", "Usage basis", authorId);
        db.Entry(passage).Property(item => item.Id).CurrentValue =
            Guid.CreateVersion7(DateTimeOffset.UnixEpoch.AddMilliseconds(timestamp));
        var question = passage.AddQuestion(QuestionType.TrueFalseNotGiven, "Excluded question", 1);
        question.SetAnswerKey("True");
        question.SetExplanation("Private explanation", evidenceSentence: "Public passage body");
        question.VerifyAnswerKey(authorId, DateTimeOffset.UtcNow);
        passage.Publish(DateTimeOffset.UtcNow);
        db.Add(passage);
        return passage;
    }

    private static Lesson AddLesson(BandUpDbContext db, int timestamp, string title, bool published = true)
    {
        var lesson = Lesson.CreateDraft(title, "Public lesson body", QuestionType.TrueFalseNotGiven, 0);
        // Distinct UUIDv7 timestamps make the PostgreSQL key order independent of the random bits.
        db.Entry(lesson).Property(item => item.Id).CurrentValue =
            Guid.CreateVersion7(DateTimeOffset.UnixEpoch.AddMilliseconds(timestamp));
        lesson.AddExample("Public evidence", "Public paraphrase", 1);
        if (published)
        {
            lesson.Publish();
        }
        db.Add(lesson);
        return lesson;
    }

    private sealed class RecoverableEncoder : ISearchIndexEncoder
    {
        public bool Recovered { get; set; }
        public int FailedCalls { get; private set; }
        public SearchIndexVersion Version => SearchPersistenceTests.Chunker.Version;
        public int MaxBatchItems => 8;
        public int MaxTextCharacters => 4096;
        public int MaxBatchCharacters => 32768;
        public int MaxTokens => 256;
        public int Dimensions => 384;

        public Task<float[][]> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Recovered && texts.Contains("Temporarily invalid"))
            {
                FailedCalls++;
                throw new InvalidDataException("Test failure before correction.");
            }

            return Task.FromResult(texts.Select(_ =>
            {
                var vector = new float[Dimensions];
                vector[0] = 1;
                return vector;
            }).ToArray());
        }
    }
}
